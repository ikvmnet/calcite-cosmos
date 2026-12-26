# Outstanding work

What a complete adapter would have, sized and reasoned, so that the next session picks up an argument
rather than a list.

**Sizes.** *Small* is a translator case and a test. *Medium* is a node, a rule, or an SDK surface.
*Large* needs a design decision recorded in `DESIGN.md` before any code.

**On finishing.** When an item is done, remove it — the entry, its rationale, and any *done* marker
elsewhere in this file. This file holds only work still to be done; what was decided belongs in
`DESIGN.md`, what was built is visible in the code and its tests, and history lives in git. A *done*
paragraph kept here is a second copy of one of those, aging independently.

**On testing a change.** Before believing a test covers what it claims, check that it *fails without
the change*. This has repeatedly told both stories: fixes whose tests genuinely depended on them, and
guards that turned out to be dead code — the case they guarded already unreachable. Neither is
visible from a green suite.

**On evidence.** Where a claim about the service is unverified it says so. The emulator has disagreed
with Azure in both directions — accepting an `ORDER BY` over an unnest alias that Azure rejects, and
rejecting the full text search Azure runs — so "the reference says" is not a measurement. Point
`COSMOS_TEST_ENDPOINT` and `COSMOS_TEST_KEY` at a real account and the suite runs against one.

---

## 0. Resuming

**661 passing on net8.0 and net10.0 alike** against Apache.Calcite 2.0.1-pre.103, with the six
service-backed classes excluded — no account and no emulator, so that run says nothing about them and
they were not run at all. The last full run, at 2.0.1-pre.64, was **731 tests: 717 passing, 14
inconclusive**; the inconclusive ones are things only a service can answer. The suite runs against one
when `COSMOS_TEST_ENDPOINT` and `COSMOS_TEST_KEY` name it, and reports inconclusive rather than
passing where the emulator cannot — and each of them detects the gap it is skipping for, so an
environment that closes one asserts rather than going quiet. Several facts in this file and in `DESIGN.md` were settled by measurement, each
time with an Azure account, used and deleted. **Not yet measured against an account:** the view
spellings and the case folds added to the differential corpus with #83 and #84.

No PRs are open and nothing is parked; `main` is where the work is and a new branch starts from it.

Reading, writing (`INSERT`, `DELETE` including the whole-partition form, and `UPDATE` of the map
column as a whole-document replace), the lookup join, partial aggregates, `DISTINCT`, the scalar
functions and the diagnostics surface are complete and covered, but for an `INSERT … VALUES` through a
connection (section 3). What remains below is not started.

**The Cosmos functions are now nameable through a connection**, a `CosmosSchema` and a
`CosmosAccountSchema` declaring them where the catalog reader looks — so full text search is no
longer the one feature a supported host could not use, and `CosmosConnectionFunctionTests` is the
proof, against a real `DbConnection` over a model document. Chaining `CosmosOperators.Instance` is
optional now rather than required, and is still the route for a host that assembles its own planner.
One thing did **not** come with it: `ORDER BY RANK` still does not survive a connection, for a reason
that is about plan shape rather than about names, and it is the first item under section 4.

**And a declared index now decides whether a full text or vector function pushes at all.**
`CosmosContainerMetadataReader` reads the container's full text and vector declarations — policy and
index both — and the translator refuses a call over a path named by neither, which is a plan-time
refusal that names the path in place of the service's bodyless 400. The second legality gate after
`IsSortSupported`; see `DESIGN.md` under *The declaration decides whether a full text or vector
function pushes*, and the open measurement under section 5.

**Declared columns were built and then dropped, and they are not coming back.** A caller-declared,
typed document path promoted to a real column — through a `columns` operand — would have given three
things a type to work with: a patchable `UPDATE` target, an argument the nullable-aggregate rewrite
could fire on, and a declared temporal representation. The decision against them has been taken more
than once and is recorded in section 7. The row model is the document column, `DOC`, and a query
works off that. What answers the dependency instead is the service's own type predicates —
`IS_NUMBER`, `IS_STRING`, `IS_DATETIME` and the rest — which say per row, at query time, what a
declaration could only promise; see *Rewriting a typed comparison into one the service can evaluate*
in section 4.

The fourth, **a sort key that can be non-nullable**, turned out not to need a declaration at all: a
query that removes the nulls itself settles the null placement, and the planner already carries
that fact. It is done for the promoted columns and out of reach for an unpromoted document path —
and *why* it is out of reach says more about the surface than the original argument did. See
section 7.

### Running the sample

```
dotnet run --project samples/Apache.Cosmos.Sample/Apache.Cosmos.Sample.csproj
```

It needs the Cosmos emulator on `localhost:8081` and prints the docker command if it is missing. It
seeds both sources and is safe to re-run. What it demonstrates is the lookup join across two adapters:
the CSV side's three product ids are pushed into Cosmos, so the container is filtered at the service
rather than read whole.

### Integration requirements, recorded in the user manual

Three things trip a host and fail with messages that name nothing useful: the calc rules must run as
a *pass* after the planner (`Programs.CALC_PROGRAM`'s shape — given to Volcano they do nothing), a
model must name `CosmosSchemaFactory` assembly-qualified with the assembly already loaded, and
`defaultNullCollation` defaults to the opposite of the service's null placement, so every sort on a
document path silently declines until the connection says `LOW`. The manual in `docs/` carries all
three with the reasoning — chapters 2, 9 and 21.

### Where to start

1. **Whether an RU estimate can be inferred at all** (section 1) — cheap to settle and it gates
   two things: the cost model in RU, and the toolbox model in `DESIGN.md`, since a *k*-way split
   currently scores *cheaper* than the statement it replaces and would be chosen for the wrong
   reason.

### `CosmosReasoningTests` leaves its database behind — *small*

Every other class that makes a database deletes it as it ends, most naming it for the run on an
emulator (Appendix E.5). `CosmosReasoningTests` seeds no document, so it keeps one name, but it also
never deletes what it makes: the first test that asks for a service creates its database and an
`items` container, and every account it ran on keeps them, on an emulator an empty container the next
run reuses, on a provisioned Azure account a container with throughput of its own. A class fixture that
deletes the database as the class ends, as the others do, would leave nothing.

---

## 1. Statistics and the cost model

`getStatistic` reports keys from declared metadata and a row count read from the service; the cost
model is still inference over constants. Everything here is a read of something the service already
knows, or the model those reads deserve.

### Document size into the cost model — *small*

Average document size is already derived from the container's resource usage and not yet used. It is
what a row costs to move, which for a row model carrying whole documents dominates.

### Provisioned throughput — *small*

`ReadThroughputAsync`. Not needed to compare two plans, but it is the denominator that turns an RU
estimate into a latency estimate, and it distinguishes a container that can absorb a scan from one
that cannot.

### Feeding `RequestCharge` back — *large*

The measured charge is on the `cosmos.request_charge` histogram and the `cosmos.query` span. A
measured charge for a query shape is worth more than the estimate that was used to choose it, but a
cost model that learns needs somewhere to keep what it learnt. Statistics now have a lifetime and a
way for a caller to end it; what they still lack is a writer other than the service.

### Per-partition skew — *not available; recorded so nobody looks again*

Per-partition storage is an Azure Monitor metric, not data plane. The count is reachable and the
distribution is not, so a hot-partition estimate would have to come from outside the adapter.

### A rebuilt root leaks its client — *small*

The provider answered the question this entry used to ask. Since `Apache.Calcite.Data` 2.0.1-pre.267 a connection
draws on a `CalciteDataSource` shared by every connection with an equivalent connection string, so the model is read
and `CosmosSchemaFactory.create` runs once per data source rather than per connection; a host wanting the schema
object itself registers it with `CalciteDataSourceBuilder.AddSchema`. `CalciteConnection.RootSchema` is now read-only.
The manual (chapter 6) documents both; what a schema learns still hangs off the schema, and nothing here should grow a
process-wide cache, and none does: `CosmosFunctionBodies.Paths`, the last, is parsed per call since #243, and F's
default graphs and the rendering oracle are each schema's now (*S's state was the process's*, section 10).

What is left is disposal. A pooled data source is released after `ConnectionIdleLifetime` with no
open connection, and the next connection builds a new root — and with it, through `endpoint`, a new
`CosmosClient` — while the old client is never disposed. The provider disposes every `IDisposable`
schema on a released root, so `CosmosSchema` and `CosmosAccountSchema` can now release the client they
created. Only one they created: a client from `clientFactory` may be shared and is the factory's to
dispose.

A rebuilt root also starts the planner over: the schema's reasoning (`CosmosReasoning`) — its generations, every
compiled declaration and every statement's tree, its rendering graph and the answers it remembers — goes with the old
root, and the new schema compiles again. A schema added with `AddSchema` that implements `IDisposable` is disposed
each time a root holding it is released, `Clear()` included, though the same instance is added to the next root.
`CosmosSchema` is not disposable yet, but is to become so for the client above: disposal must then leave such a schema
usable, its reasoning above all, which is why `CosmosReasoning` holds nothing disposable.

### Statistics after pushdown — *large*

Flink collects connector statistics *after* partition pruning and filter pushdown, so the number the
planner sees describes the scan it will actually do rather than the whole table. Here that would mean
a row count for a partition-pinned scan rather than for the container — which is the difference
between costing a single-partition read and costing everything. It needs a statistic attached to a
`RelNode` rather than to a table, which is a larger change than it sounds.

### A cost model in RU — *large*

The above are inputs; this is the model. Cosmos charges in RUs and the current model multiplies
Calcite's abstract cost by constants. A model in RUs — a point read is 1, a query is 2.3 plus scanned
size, a cross-partition query is that times the fan-out — would make pushdown decisions comparable
with in-process alternatives on a real scale rather than a notional one.

### Can an RU estimate be inferred for a plan at all? — *investigate first, then implement or not*

The item above assumes a number can be produced *before* the query runs. That is not settled, and it
is the thing to settle first, because the rest is wasted if it cannot.

**What the service offers.** The charge, after the fact, which the adapter already records on
`cosmos.request_charge`. Query metrics in the diagnostics naming what the charge was made of —
retrieved document count and size, output count and size, index hit counts. Index metrics, already
reachable through the `indexMetrics` operand, saying which indexes a statement used. What does not
exist is a dry run: Cosmos has no `EXPLAIN` that prices a statement without executing it, so nothing
can be asked, only computed.

**So an estimate would be analytic over inputs the adapter already holds** — row count from
statistics, average document size (derived and still unused, per the item above), Calcite's own
selectivity for the pushed predicate, the projection width, and `PartitionKeyIsComplete` for the
fan-out multiplier. The coefficients are measurable rather than guessable: fit them against a matrix
of shapes on a real account, which is what `CosmosLookupRoutingMeasurementTests` and the *spelling is
not a price* table already do on a smaller scale.

**The bar is lower than it looks.** The planner ranks plans; it does not report a bill. An estimate
wrong by a constant factor but right in its ordering is worth as much as an accurate one, which
makes this far more tractable than predicting a charge.

**Two ways it fails, which is why the answer may be no.**

- *Comparability.* Cosmos nodes would cost in RU while the in-process side costs in Calcite's
  abstract units, and the conversion between them is itself a guess. A wrong conversion is worse
  than today's flat `CosmosConvention.CostMultiplier`, because it is wrong with confidence and at
  scale.
- *Account dependence.* If the coefficients move with indexing policy, document size distribution,
  or serverless versus provisioned, a fit taken on one account mispredicts on another — at which
  point *Feeding `RequestCharge` back* is the honest route, since it measures the account in hand
  rather than assuming one.

**What would settle it.** Not "how close is the estimate" but "does it order a set of real plan
alternatives the way the measured charges do". A disagreement on ranking is the only error that
costs anything, and the measurement is cheap given the harness that exists.

---

## 2. Execution paths

Queries execute through `GetItemQueryStreamIterator`, with a pinned `id` and complete partition key
recovered as a point read. The SDK's other cheap routes are unused.

### The document column through a point read — *small, needs a decision*

`SELECT *` or `DOC` by partition key and `id` runs as a query, routed to one partition, rather than as
the 1 RU read its predicate allows. It used to take the read and fail, reading `DOC` as `VARCHAR`
(review probe H4l). Serving it from the read is not a matter of reading it as JSON instead: measured
on the emulator, `ReadItem` returns the document in the order it was written, at another indentation
and with `_self`, where the query reorders it and leaves `_self` out; `ReadMany` differs from the
query in indentation. `DOC` is the service's bytes by design, so the read would make it a different
string depending on whether the statement pinned an `id`. A grouping is another route: on the emulator
release EN20260907 a pushed `GROUP BY c."DOC"` returns each document nested in its group's object at
another indentation than a query's, so the key, and a `HAVING` comparing it with a document's text as
a query reads it, differ from Calcite's plan, which keeps 14 of 15 groups where the pushed grouping
keeps 15; EN20261019 answers compact text on both routes. Recovering the read means deciding `DOC` is
a JSON value — re-serialised to one canonical text on every route, with the system properties settled
— which changes what every `SELECT *` returns. Measure against a real account first: whether a query
there carries `_self` and the written order is the first question.

### A typed accessor through a point read — *small*

A pinned `id` and partition key whose projection includes `JSON_VALUE(… RETURNING INTEGER)`, or any
typed accessor with a type's test — not a date or a time, which is computed in process, its
`RETURNING` raising over every stored string, nor `DECIMAL`, which addresses no path — runs as the
routed query rather than as the read.
The column is written through its type's guard, `IS_NUMBER(p) ? p : null`, so that an object at the path reads null as
Calcite reads it; read out of the document, the same object failed the read as the integer the plan
declared (the typed container's `label`, by `id` and by a batch; `DESIGN.md` under *Not every
statement is a query*). Its rendering is no longer the path, so `DocumentRowBuilder` withdraws the
read, as it does for the text accessor. Keeping the read means applying the type's test to the read's
document before the reader sees the value — `CosmosFunctionBodies.IsNumber` and `IsBool` are those
tests in process — which the converter would have to be told per column, the rendering being Cosmos
SQL text it cannot evaluate.

### A read is priced where the converter withdraws it — *small*

`CosmosFilter.RequestUnits` prices a filter as a point read from its own condition, and the read is
withdrawn after planning wherever the statement rules it out: a computed or guarded column, the
document column, or a second filter conjoining into the `WHERE`. The rows are right either way; the
planner compares a route it will not take. Asking the walk whether the filter's input wrote a `WHERE`,
and whether the projection above reads every column as its path, would price what runs.

### A container whose name no rule's description can hold fails every query — *small*

`CosmosConvention` names itself `COSMOS.` and the container's name, the description of each rule bound to
it holds that name, and Calcite refuses a description with any character but an ASCII letter or digit,
white space or one of `-_.,:()[]`. So every query of a container named `it's`, `a+b`, `a@b`, `a$b`,
`ünï` or `数据`, which the service creates, raises *Rule description '…' is not valid* in planning and
sends nothing, where Calcite answers. A statement that reads two containers of one name in two databases,
through an account-level schema or two schemas of one model (`docs/04-models.md`), fails there too, since
the planner refuses a second rule of one description: *Rule's description should be unique*. The fix is a
convention's name that writes any other character as one of these and is one container's alone, by the
database in it or a number of its own.

### The sample against SQL Server — *small*

Apache.Calcite 2.0.0-pre.3 fixed the ADO.NET adapter against SQL Server
([calcite-dotnet#24](https://github.com/ikvmnet/calcite-dotnet/issues/24)), so the sample's CSV side
can become the SQL Server it was meant to be — a one-line change, plus the SQL Server the sample
would then need running beside the emulator, which is the actual decision. Nothing in CI runs the
sample either way; it was last verified by hand against pre.3.

### Change feed — *large*

`GetChangeFeedIterator` is a fundamentally different read: ordered by `_ts` within a partition,
resumable, and the basis of every incremental pipeline built on Cosmos. It is not a table in the
relational sense — it has no end — so exposing it means deciding what it *is* to Calcite: a table
function taking a start time, a streaming source, or something a caller drives and the adapter only
materializes.

### Continuation tokens — *medium*

A query's continuation token makes a result resumable, and the adapter reads every page eagerly within
one enumeration. `GROUP BY` and `DISTINCT` results are documented as not resumable, which is a
constraint on where this can apply rather than a reason not to.

**Not for a string order, measured.** On the probe account, across two physical partitions, a
cross-partition `ORDER BY c.s` resumed page by page from each continuation token in a new iterator lost 3
to 5 of 28 rows, and at a page of 5 descending repeated four rows four times over: the token's
`resumeValues` are compared by code point at the service, where the merge had emitted by UTF-16 code unit.
No check of the rows that arrive can see a row that never does, so the reader of an anchored order
(`DESIGN.md`, *The anchored read*) reads every statement through one iterator from its start, and a
resumable cursor would have to keep to that, or resume only orders proved when the plan is made.

---

## 3. Writing

Writes are item CRUD behind a `TableModify` — Cosmos SQL has no DML, and does not need to for the
adapter to write. What each statement does and refuses is recorded in `DESIGN.md` under *Writing*.

### `INSERT … VALUES` cannot be planned through a connection — *small*

`INSERT INTO "plain" ("DOC") VALUES ('{"id":"n1","category":"v9"}')`, of the form the manual opens its
chapter on writing with, raises `CannotPlanException`, *Missing conversion is
LogicalTableModify[convention: NONE -> CLR_CURSOR]*, through the connection the README opens, one row or
two. The adapter's rules join a statement's planner when a node of its convention enters the plan
(`CosmosConvention.register`), which is a scan, and this statement scans nothing: `INSERT … SELECT` from
a container plans and writes, a selected constant too. The tests give a planner of their own the rules
(`CosmosTableModifyTests`, `CosmosTableModifyRuleTests`), so none sees it. The fix registers a
container's rules where its table is what a statement writes, with a test through a connection.

### `UPDATE`, the patch tier — *medium, and the blocker is a way to write it, not a type*

`SET "DOC" = …` executes as a whole-document replace. What remains is the cheap tier: a targeted
`SET` of a plain document property as `PatchItemAsync`, sending changed properties rather than the
document. The execution ladder above it (static decomposition via a mutation operator, the diff and
blind-patch optimizations) is recorded in `DESIGN.md` under *Updating*.

**This entry used to say the tier was blocked on a typed column, and that was wrong.** A patch sends
whatever value it is handed, so no type is needed, and the path is written in the *statement* rather
than declared anywhere — a planner can see that a single-path `SET` is not a whole-document replace
without anything being declared. What is missing is a way to *write* the statement, and there are
three walls, each measured:

**The substrate is not the blocker.** `DOC` is `VARCHAR`, so Calcite's SQL/JSON family type-checks
over it: `SET "DOC" = JSON_SET(c."DOC", '$.data.name', 'x')` converts and plans, arriving as a
`CosmosTableModify(updateColumnList=[[DOC]])` over a calc holding the expression — the shape a patch
rule would match, intact.

**And there is no in-process fallback to be afraid of.** `TableModify` has no implementation in the
CLR conventions at all — *Missing conversion is LogicalTableModify\[convention: NONE ->
CLR_ASYNC_ENUMERABLE\]* — so an `UPDATE` whose expression the adapter declines fails to plan rather
than evaluating in memory and writing a re-serialised document back.

**Nor is there anything to render into a Cosmos query.** Measured against a real account: Cosmos has
no JSON-transform function under any of a dozen names, no object spread, no `ArrayToObject` to undo
`ObjectToArray`, and **no `UPDATE` statement** — *SC1001, syntax error near 'UPDATE'*. The targeted
write is the item API, `PatchItemAsync` with `set`/`add`/`replace`/`remove`/`incr`, ten operations to
a call. So a rule reads the path and the value out of the SQL expression and issues patch operations;
nothing is rendered.

**The shape chosen is the document column, `DOC`.** Typed `VARCHAR`, so the standard `JSON_SET`,
`JSON_REPLACE`, `JSON_INSERT` and `JSON_REMOVE` type-check against it — operators every tool already
knows, nothing new to name. The column is a handle rather than a representation: on the write path it
is never built, and projected it is handed over as the service returned it.

The alternative considered and not taken was **adapter-declared operators over a non-standard type** —
one family of functions nobody outside this adapter knows, where the JSON family is already in every
tool.

**Reads through `DOC` are worth more than they look, and that is the surprise.** The read side was
first written off here on the grounds that Calcite's SQL/JSON functions are string-typed, so pushing
`JSON_VALUE(c."DOC", '$.price')` down as the bare path `c.price` would hit the same wall as
projecting a cast to text — the service answering with a number where the plan declared text, which
`CosmosJson.GetString` refuses. That is wrong: SQL:2016's `RETURNING` clause is implemented, and
Calcite honours it. Measured:

```
JSON_VALUE(doc, '$.a')                       ->  VARCHAR(2000)
JSON_VALUE(doc, '$.a' RETURNING INTEGER)     ->  INTEGER
JSON_VALUE(doc, '$.a' RETURNING DOUBLE)      ->  DOUBLE
JSON_VALUE(doc, '$.a' RETURNING BOOLEAN)     ->  BOOLEAN
JSON_VALUE(doc, '$.a' RETURNING TIMESTAMP)   ->  TIMESTAMP(0)
JSON_VALUE(doc, '$.a' RETURNING INTEGER) + 1 ->  INTEGER
JSON_QUERY(doc, '$.a')                       ->  VARCHAR(2000)   genuinely text, a JSON fragment
JSON_EXISTS(doc, '$.a')                      ->  BOOLEAN
```

So the declared type matches what the service returns, and rendering the call as a path is sound.
The field comes out **nullable** even over a `NOT NULL` column, which is right — a path may be
absent. And the clause survives inside a view: a model view selecting
`JSON_VALUE(p."_etag", '$.a' RETURNING INTEGER) AS "N"` presents `N` to a `DbDataReader` as
`INTEGER`/`Int32`, over three rows.

**Which reaches past this entry.** A typed column over a document path is the surface section 7
rejects, and this is one written in standard SQL, in a view, with no operand and nothing declared to
the schema — which is the whole difference. It is still the caller's word — but a wrong word fails rather than lies: `RETURNING INTEGER`
over a path holding a string makes the service return a string where the plan declared an integer,
and `CosmosJson` refuses to coerce it, which is the opposite failure mode from the one section 7
declines an operand for. What it does **not** give is a `RexInputRef`: a `JSON_VALUE` call is an
expression like `ITEM`, so predicate flow, keys and distinctness stay where they are. Section 6's
split holds; this answers the typed half and not the reference half.

**Every pushdown resolves its path in one place.** A filter, a projection, a sort key, an aggregate
argument, an unnest array, the partition key extractor, and the full text and vector legality gates
all ask `CosmosRexPaths.TryResolvePath` for a document path, and `WriteCall` renders the call as
that path. Measured through a connection: projection, filter, sort, sort with fetch, `GROUP BY`,
`DISTINCT`, a nested path, a bracketed name, an array subscript, a numeric comparison, `IS NOT NULL`,
`UNNEST` and the lookup join from either side all push, and a path assembled at run time is declined
for all of them at once.

The shape a view is made of took its own measurement: `CAST(… AS VARCHAR) = 'text'` over a
`JSON_VALUE` was not dropped, because the test was that the operand is typed `ANY` and Calcite types
the accessor `VARCHAR(2000)` (#71). The cast is now dropped over it too, on a measurement of
Calcite's own runtime that the accessor renders what the cast over `ANY` renders and applies no
width. What is deliberately *not* carried over is the same cast in a projection: `JSON_VALUE` answers
null for an object or an array where the reader renders one, so a view's text columns stay in
process. Recorded in `DESIGN.md` under *Casts over document values*.

**The bare accessor is a conversion, and the measurement above compared plans rather than rows.** Measured
against Calcite's runtime, `JSON_VALUE(doc, '$.x') = '30'` keeps the document storing the *number*
30, because SQL:2016 casts the scalar to the returning type and the default is a character string;
pushed as `c.x = '30'` it did not. The adapter behaves like Calcite, so the equality is now held to
the cast form's literal test: unambiguous text pushes, and anything else is declined and the split
rule pushes what it implies — `c.x = '30' OR c.x = 30`, the string or the number, under the
comparison Calcite makes. The same disjunction serves the cast form. *Settled by measurement:*
`RETURNING` a non-text type converts nothing in Calcite — it asserts the Java class and throws on
disagreement — so a comparison through one pushes exactly,
as it did, and needs no bound; `DESIGN.md` records the measurement. **Except `DECIMAL`, which that
measurement never put a string under:** it parses, and is now read as the cast it is (below).
*Settled by the same measurement:* the
other operators over the bare text accessor — `<>`, the ordering comparisons and `LIKE` — diverged in
both directions over the `typed` container, and are now declined and weakened to the case the two
agree on, `NOT IS_STRING(x) OR <comparison>`. The string case is exact, the rendering being the
value; every other document reaches the recheck. The same holds over a *view's* column bound to the
accessor, which is the spelling every typed caller writes and which had been pushed raw (#83);
`DESIGN.md` records it under *Projecting a cast to text*. `ORDER BY` was measured alongside them and
did not diverge, so nothing was done to it — which is a statement about that corpus rather than a
proof, and a sort still has no weakening to fall back on if one is found.

*Settled by the soundness review's probes:* the operators *beneath* a comparison, and the null test.
`UPPER(label) = 'TRUE'`, a concatenation, a length and a `CASE` arm each read the rendering as a value,
and a string function is undefined at the service over the number the accessor renders as text; they
are declined unless the container declares the path a string. `IS NULL` and a negated equality take the
accessor's null set rather than the path's. `DESIGN.md` records both under *Expression translation*.
Still open from the same probes, and outside the translator: a point read and a batch of them ignore
`DISTINCT` (H); the lookup join compares a key's rendering against the raw value (I); `SELECT DISTINCT`
binds its keys to paths where the aggregate binds null (J); and an `UNNEST` probe under a lookup join
fails at implementation (K).

`<>` over the accessor against unambiguous text could now push exactly, guarded by
`IS_PRIMITIVE` in the position that needs a guard. It is declined and weakened as before; pushing it
is an addition the corpus would have to show agrees, not part of the repair.

*Settled by the review of those fixes,* which swept their neighbours on the fixed branch and on `main`:
a comparison read as a value rather than for its truth (projected, grouped by, or the operand of another
comparison) is declined where Calcite types it nullable; a cast to text with a width is no longer taken
as the rendering, by the comparison or by the fact and partition-key extractors; a rendering inside a
`VARIANT` box is seen through by the comparison, `LIKE` and the null test; a grouping key or `DISTINCT`
column read as text pushes only over a declared string; `+ - * %` in a decimal fraction is declined; a
text `JSON_VALUE` is no longer a document an accessor addresses through; and a field bound to a typed
accessor carries its type test. `DESIGN.md` records each. What that leaves, each a recovery rather than
a repair:

- **Grouping by text over a path nothing declares** — *medium*. Section 4 carries it, beside the sort.
- **`COALESCE(JSON_VALUE(x), 'lit') = 'unambiguous'`** — *small*. The equality never reaches the case
  where the fallback and a rendering could be confused, so with the accessor's null test it could push
  exactly. Corpus cases over each JSON type in `typed` first.
- **A comparison read as a value** — *small*. An ordering against a constant measured right — the
  service's ordering across types is undefined over a null and reads back null — and the others could
  be written under a ternary on their operands' null sets. Neither is worth a second rule until a
  projected comparison is a shape someone writes.
- **Integer overflow** — *a decision, recorded*. Pushed, and computed rather than wrapped; see
  *Verified against the emulator* in `DESIGN.md`. A declared numeric range could prove an integer sum
  fits, and let the adapter decline only the arithmetic that might not. A selected comparison with such
  a sum in a `VARIANT` box is made in process over the sum the service selects, so it fails where the
  sum leaves `INTEGER`: `CAST(j * 2 AS VARIANT) = CAST(5 AS VARIANT)` over a `j` of 2147483647.

*Settled after that review,* by the review of the predicate oracle's gate: `RETURNING DECIMAL` parses a
stored string — `"2"`, `" 2 "` and `"2.0"` are each 2 to it — where every other numeric and boolean
`RETURNING` asserts its class (`CalciteJsonValueMeasurementTests`). It was written as the path, losing
the strings at the service, and read by the fact extractor as the path holding the number, which over a
declared string rewrote the filter to `FALSE`. It now addresses no path, and a comparison through it
pushes the window a cast to a number pushes. The corpus gained a declared container and twenty
statements, fourteen of which answered differently before. What that leaves:

- **`RETURNING DECIMAL` over a path declared an integer** — *small*. The parse of a whole number is the
  number, and the service keeps a stored integer exact at any size (*Verified against the emulator*), so
  over a declaration that admits nothing else the accessor is the value at the path and could be written
  as one: a column, a sort key, a grouping key, an exact comparison. A path declared `number` is not
  enough — a stored `0.1` parses to the double's binary expansion, which `= 0.1` under `DECIMAL(10, 1)`
  is false of, and the projected value carries it. The gate needs the facts, which `IsJsonAccessor` does
  not have, so it is a reading beside the refusal rather than a hole in it. Measured over `declared`'s
  `n` first. The same reading would make the clause a second spelling of the numeric-string lowering
  (`CosmosFactRewriter.NumericAccessorOf`), which reads only the cast.
- **`<>`, a negated equality, `IS NOT NULL`, and a literal with more digits than the clause** —
  *small*. They pushed nothing, not even the `IS_DEFINED` every comparison implies, because
  `CosmosFilterSplitRule.CollectPaths` found no path in an accessor that addresses none. *Since the switch*
  S reads the clause: `<> 2` and `NOT (= 2)` send the path's presence and `IS NOT NULL` is exact
  (differential 323–325), and the walk went with J (g18). The last, `RETURNING DECIMAL(10, 2) = 2.255`,
  where Calcite casts the value up to `DECIMAL(11, 3)`, is the shape of §10's *A typed reading compared
  with a fraction keeps no presence*.

*Settled after that,* by the review of the fix: the window was wrong past 2^53, and so was every exact
literal. The service reads a number sent with a point as a double, and keeps a stored integer exact, so a
bound loosened by one around 2^60 came back as 2^60 and `RETURNING BIGINT = 2^60 + 1` matched 2^60.
`CosmosRexLiterals.TryGetExactNumberValue` now sends a whole number a double does not hold as a `long`,
and a cast to `DOUBLE` reads no window from 2^52, where a stored integer and the literal each round by
half a unit. A literal cast down to a `DECIMAL` its whole digits do not fit raises in Calcite on every row,
and no window is read from it, where one answered nothing and a declared maximum rewrote it to `FALSE`.
`declared` gained `v` and sixteen statements, ten of which answered differently before. What that leaves:

- **A double's window past 2^52** — *small*. It states nothing there, which is sound. Loosening each side
  by the double's unit in the last place at the bound, rather than by one, would recover it.
- **A number no value serves** — *small, and rare*. A literal a hair from a whole number,
  `2.9999999999999999`, or a whole number beyond a `long` the double does not hold, is declined, and a
  bound of one is not stated; a parameter's value of one fails the execution where a conjunct the translator
  keeps sends it, the rendering graph placing no `DECIMAL` comparison. Sending the nearest double on the side
  the comparison allows would serve a bound, though not an equality.

Two things the measurement settled that are worth keeping. `UNNEST` needs `RETURNING <type> ARRAY`,
which is what names an array type — **and either accessor may carry it.** This entry used to say
`JSON_QUERY` is `VARCHAR(2000)` whatever it is asked for and can never be an unnest source; that was
wrong, and wrong about the accessor that actually works. A wrapper clause leaves it `VARCHAR`, but a
`RETURNING` does not, and measured, `JSON_QUERY(…, '$.v' RETURNING VARCHAR ARRAY)` answers
`string[2]{a,b}` where `JSON_VALUE`'s answers null. Pushed down the two are indistinguishable — every
spelling renders `JOIN t0 IN c.tags`, the adapter reading the path rather than the function — so the
correction costs nothing here and matters entirely to a plan that does not push. And the accepted path grammar is `$` followed by `.name`, `['name']` and `[0]` steps: a
wildcard, a descent or a filter is refused rather than approximated, and the path argument must be a
literal for the reason the full text functions' first argument must be.

**The same spelling projected meant something else, and that was a bug rather than a limit (#119).**
Every `JSON_VALUE` was rendered as the bare accessor's guard, `IIF(IS_PRIMITIVE(p), p, null)`, and
read as text — whatever the `RETURNING` clause said. `IS_PRIMITIVE` is false of an array, so the
array a traversal read elements out of was null as a column; and a scalar `RETURNING` carried the text
reading into a column the plan had declared a number, which the row builder could not hand over at
all. The guard and the reading now follow the accessor and its declared type: `IS_PRIMITIVE` and text
for the bare accessor it was written for, the bare path and the declared type for a scalar
`RETURNING`, and — on `JSON_QUERY` — `IS_ARRAY` and a `java.util.List` for an array one. An array
`RETURNING` on `JSON_VALUE` is refused outright rather than rendered, which reverses what #119 first
shipped; the paragraph below says why. `DESIGN.md` records it under *Projecting a cast to text*.
**`JSON_QUERY`, the mirror, is handled too now** — it was wrong in the way this was and in the other
direction besides: the bare path was sent and read as the declared `VARCHAR`, so the object or array
the function exists to return was refused by `CosmosJson.GetString` while a scalar came back as
itself, where SQL/JSON says null. It renders guarded by the complement of the scalar guard,
`IS_OBJECT(p) OR IS_ARRAY(p)`, and reads as `CosmosReading.JsonText`.

**And the array `RETURNING` on `JSON_VALUE` is refused rather than rendered — a reversal of what #119
shipped, on the same measurement read differently.** Measured at `JsonFunctions.jsonValue` itself,
with no plan, no code generation and no reader in the way, the extraction is scalar-only: an array
`RETURNING` answers null over an array and throws over a scalar, while the validator admits the array
type and `UNNEST` consumes it. #119 read those as defects and rendered the array at the service. What
that missed is that SQL restricts the clause to a predefined scalar type and gives `JSON_QUERY` for
structure, so there is no construct here to be faithful to — only a spelling Calcite accepts. Giving
it a meaning invents one, and invents it *only here*, so a query moved off this adapter silently
returns different rows; and under `ERROR ON ERROR` the engine raises, which a pushed column cannot
reproduce at all, so rendering could only ever have been right for one of the two clauses. The column
is left in process, where a caller gets null or the raised failure exactly as the engine gives them.
[CALCITE-6208](https://issues.apache.org/jira/browse/CALCITE-6208) — which tunes element nullability
for exactly `unnest(json_value(col, '$.c' returning bigint array))` — is the strongest case the other
way, and `DESIGN.md` answers it: a JIRA touching an example is not a construct, and the measurement is
against a release that already has that fix. **Nothing upstream is filed for the extraction itself**,
and filing it is the owner's call.

**The traversal goes with it, and that is what makes the refusal mean anything.** A first pass
refused the column and left `UNNEST(JSON_VALUE(…, '$.tags' RETURNING VARCHAR ARRAY))` resolving to
the path — measured, still `CosmosUnnest` over the scan — which moved the divergence rather than
removing it: in process the null array unnests to *no rows*, which
`CalciteJsonValueArrayMeasurementTests` pins, so the adapter answered rows the engine does not. The
refusal therefore lives in `IsJsonAccessor`, the one gate a projection, a filter, a partition key and
a traversal all pass through, and the spelling addresses no path in any clause. The cost is named
rather than hidden: a caller who wrote it and got rows now gets none, because that is what the
statement means. `UNNEST(JSON_QUERY(… RETURNING VARCHAR ARRAY))` agrees pushed and in process and is
where such a caller should be pointed.

**What is left is the patch tier itself** — the rule matching a `JSON_SET`, `JSON_REPLACE`,
`JSON_INSERT` or `JSON_REMOVE` call over `DOC` in a `TableModify`, a `PatchItemAsync` on the
writer, the routing in `CosmosCursors`, and the refusal of every form that cannot be rendered. The
column and the reads are in; the write is not.

### A write whose sub-query reads its own container — *medium, documents Calcite keeps are removed*

`CosmosCursors` deletes each row as it reads it, and a join that asks the sub-query again for the
next row finds the earlier documents gone. Over four documents of `a` whose `n` is 10, 5, 2 and 1,
through the README's connection,
`DELETE FROM t AS c WHERE c."$.k" = 'a' AND n >= ALL (SELECT n FROM t)` can remove all four where
Calcite removes the first, and beside the key `EXISTS (SELECT 1 FROM t AS d WHERE d."id" = 'd0')`
can remove one where Calcite removes all. With `ForceDecorrelate` false, and in the host Chapter 21
describes, a correlated `EXISTS` over the rest of the partition leaves one. An `UPDATE` replaces so
too. The fix is for a write to read its rows before it writes one.

### A write whose plan holds no scan — *small, the statement fails through a connection*

`INSERT INTO "products" ("DOC") VALUES (…)`, the manual's first write (Chapter 13.2), does not plan
through a connection: *Missing conversion is LogicalTableModify*. Neither does an `INSERT … SELECT`
of a constant, nor a `DELETE` or an `UPDATE` whose sub-query Calcite folds away, such as
`NOT EXISTS (SELECT 1 FROM (VALUES (1)) AS v(x))`. The adapter's rules reach the planner with a
scan's convention (`CosmosConvention.register`), and such a plan has none. A host that registers
them itself plans it, as the tests do; none sends an `INSERT` through a connection. The fix is for
the table a statement writes to bring them.

### Whole-partition `DELETE` — *built, and run on the emulator alone*

A predicate pinning exactly the complete partition key plans as
`DeleteAllItemsByPartitionKeyStreamAsync` — one request, no query — with a probed account
capability deciding which way the rule goes, and `COUNT(*)` first for the affected count. The
design is in `DESIGN.md` under *Deleting a whole partition*. The emulator runs the request, and removes
exactly the partition named, on EN20261123 and on EN20261202 (`CosmosPartitionDeleteTests`); no Azure
account this repository can reach will.

A condition beside the key that the facts graph cannot say never fails sends a request a document:
1,331 of the 5,456 conditions made to reach this do so though Calcite answered every document tried,
among them most conversions and functions joined with a part the schema makes true. So does a
declared integer's text, `= '7'`: the graph does not say what text a stored number is.

**A key named through a reading Calcite fails on empties its partition**, such as
`RETURNING BIGINT = 5` over a key declared an integer or listed as numbers, where Calcite fails on
every document there. The ordinary `DELETE` and a `SELECT` answer it too (*The rendering graph lifts
an agreement where a raise sits beside a truth value*).

A point read and a batch of them still take every equality on the key as true of the partition it
names, and can answer a document Calcite drops: over a key listed as `[5.25, 7]`,
`RETURNING DECIMAL = 5` beside an `id` reads that document of `5.25`. The fix is to ask the equality
there as the delete does.

The emulator lists a partition whose key is `"5"` with the documents of the key `5`, and `"true"`
with `true`, so a delete of one counts both and removes one (EN20261123 and EN20261202).

**The gate is a support request, not a switch.** The capability is an account capability —
`az cosmosdb update --capabilities DeleteAllItemsByPartitionKey` — not a subscription preview
registration, which is what made it look portal-only the first time it was measured. Set on a fresh
account and reported back by `az cosmosdb show`, the operation still answers 400:

> Partition key delete feature is disabled for this account. Please contact Azure Support to enable
> it.

What remains, therefore, is a measurement on an account somebody has had enabled: that the fast
path fires, what it costs against the per-document loop, and one documented hazard worth confirming
— an index-using `COUNT` issued *during* an ongoing delete may still count the documents being
removed, which decides whether the reported count can be trusted. Hierarchical partition keys are
documented as unsupported, which the recovery condition already required.

### Transactional batch — *medium*

`TransactionalBatch` is atomic within a single partition key. That is a real transactional guarantee
Calcite has no way to ask for, so exposing it means a session-level or hint-level surface rather than
SQL.

### Bulk mode — *small*

`CosmosClientOptions.AllowBulkExecution` changes the throughput profile of many small writes
dramatically. A client factory can already set it; whether the adapter should is a question about who
owns the client.

---

## 4. Query language coverage

### Ranking and search

- **`ORDER BY RANK` does not survive a connection** — *medium, and it is a shape rather than a
  translation, and it is [#46](https://github.com/ikvmnet/calcite-cosmos/issues/46).* The functions
  are nameable from a `CalciteConnection` now, and the predicates push;
  the rank clause does not, because `CosmosRankRule` matches `Project(Sort(Project))` and a
  connection never presents that. `Prepare` plans `RelRoot.rel` and applies the root's field mapping
  by wrapping the finished plan in a calc, so the projection that discards the score is built after
  every rule has run. Measured both ways: the same statement planned from `RelRoot.project()` gives
  `CosmosRank`, and from `RelRoot.rel` gives an in-process sort over a projected `FULLTEXTSCORE` that
  then fails to implement. `CosmosConnectionFunctionTests.AScoreResolvesThroughAConnection` detects
  it and reports inconclusive, telling it apart from the emulator's own refusal.

  **Decided, and what is left is nothing.** Matching `Sort(Project)` alone was the candidate, and it
  is refused by measurement rather than by argument: `SELECT id ... ORDER BY <score>` and
  `SELECT id, <score> AS s ... ORDER BY s` reach the planner as the same plan, node for node and
  expression for expression, differing only in the name of the output column. A rule accepting the
  first would accept the second, whose score the service will not produce — a wrong answer where
  there is now an error. The fact that separates them is `RelRoot.fields`, which `Prepare` applies
  after planning, and **the prepare path is not changing**: it is `CalcitePrepareImpl`'s behaviour
  faithfully ported, and one adapter's rule is not a reason to diverge from it
  (`ikvmnet/calcite-dotnet#80`, closed on that).

  So `ORDER BY RANK` needs a planner the host assembles, and that is a limit rather than a gap. What
  did change is the refusal: a scoring function reaching code generation now says that Cosmos never
  returns a relevance score, in place of Calcite's `must implement ImplementableFunction`.

- **Price a path in the full text policy but not in the index as the scan it is** — *small; measure
  first.* The declaration gate was a refusal and is now a cost (#85), and the cost reads the union of
  the policy and the index because `CosmosContainerMetadataReader` stores one list. A path in the
  policy and not in the index runs — measured — and most likely scans; pricing it as one is one more
  list on the metadata and one more read, and the measurement that decides it is an index-metrics
  read over such a container.

- **A full text call the translator still declines fails in process, not while planning** — *small,
  and a shape rather than a translation.* The one remaining refusal is a first argument that is not
  a path. The split rule pushes the definedness the call implies and leaves the call above the scan,
  where a schema function has no body, so the caller sees `FULLTEXTCONTAINS is evaluated by the
  service and has no in-process body` at execution. A planning-time refusal needs the rule to decline
  the split where the residual carries a bodyless Cosmos function, so that the whole filter — and its
  message — surfaces at once; recorded here rather than built, since the gate that used to produce
  most of these is gone.

### Geography

The translations, the refusal and the path pushdown are in place, and every form they emit has been
executed against an account. What is left is a distance sort whose plan through a connection is not yet
verified, `CLR_ST_GEOG_ASGEOJSON`'s answer over a scalar at its path, one operator that is not offered,
a recheck nothing has asked for yet, a line between antipodal points that is the geography package's to
fix, and a polygon's ring, which the service and the package read by different rules and this adapter
has to bridge.

- **Selecting a shape materializes** — *built, by #149, and the gap is worth remembering.* Everything
  above was about reaching an *operator*, and nothing had asked what happens when the geography is
  the answer rather than an argument. `CosmosJson.GetValue` had no `GEOMETRY` case, so a projected
  shape planned, rendered, executed and raised at the first row. Latent since the operators went in
  and reachable once a projection pushed (#145). The reading is
  `GeographyFunctions.FromGeoJson`, and the projection now sends the path under the guard
  `JSON_QUERY` carries rather than bare — a scalar at the path being the one thing the two readings
  disagreed about. `CalciteGeographyReadingMeasurementTests` is the measurement.

  **`CLR_ST_GEOG_ASGEOJSON` has the same divergence and still has it** — *small.* It projects the bare path and reads it
  as JSON text, so over a *scalar* at the path it answers that scalar's text where the in-process expression answers
  null, `JSON_QUERY` being null for a scalar. The same guard closes it. Left out of #149 deliberately: it is a different
  column type and a different reading, and folding it in would have made that fix two. Over a stored shape too the
  column is the stored GeoJSON as the service sends it, not the text the function writes, which adds a `crs` member
  naming EPSG:4326: measured on both emulators, a view projecting
  `CLR_ST_GEOG_ASGEOJSON(CLR_ST_GEOG_GEOMFROMGEOJSON(JSON_QUERY(c."DOC", '$.location')))` answers
  `{"type":"Point","coordinates":[-111.5,38.3]}` on EN20261019 and the same indented on EN20260907, where Calcite's plan
  answers it with the `crs` member, and a filter above it, computed in process, reads the stored text, so `= ?` bound to
  Calcite's text keeps nothing where Calcite keeps the document, and `LIKE '%crs%'` keeps nothing where Calcite keeps
  every shape. The fix is the column read as the function writes it, or computed in process.

- **`ORDER BY` over a distance now pushes** — *built; one shape left to verify.* A distance-ordered
  query used to read every matching document and sort in process. `CosmosSort` now writes the
  expression into the clause — twice over, once selected and once ordered, because Cosmos cannot order
  by a projection alias — and `CosmosSortRule` admits the sort when the projection beneath it is a
  geodesic distance.

  Narrow on purpose. Only `CLR_ST_GEOG_DISTANCE` qualifies: the service accepts it in the clause and
  refuses `DateTimeToTicks` and `IIF` with 400, error 2206, so `CosmosProject` records that one
  expression and nothing else. And it is the whole collation or none — a second key beside it draws
  the same 2206 — which is narrower than the multi-key sort the composite-index path handles.

  **What is not verified is the shape a connection presents.** The node and the rule are covered by
  `CosmosSortTests.Implement`, which builds `Sort(Project(scan))` directly. A connection wraps the
  finished plan in a calc, which is what strands `ORDER BY RANK` in
  [#46](https://github.com/ikvmnet/calcite-cosmos/issues/46) — that case cannot project its score, and
  this one can, so the outer projection should merely drop a column that the statement still carries.
  Should. Plan the same statement from a `CalciteConnection` and see.
- **A geography parameter binds as GeoJSON** — *built, by #154, and it is what makes a parameterised
  proximity query possible at all.* The value a data context hands over is a JTS geometry, and a JTS
  geometry is not a document value: bound as itself the SDK's serializer wrote its object graph and
  the service got that in place of a shape. `CosmosJson.ToGeoJsonValue` shapes it, dropping the `crs`
  member the writer adds, so a parameter and an inlined constant say the same thing.
- **`ST_ISVALIDDETAILED` is not offered** — *small.* The one Cosmos spatial function with no
  counterpart in the geography package, and rightly so: it is the service's own rather than a geodesic
  operation anyone else has. It belongs in `CosmosOperators` beside the full text functions, which is
  where this adapter's own operators live. It answers with a document rather than a boolean, so what
  it is typed as wants deciding first.
- **`CLR_ST_GEOG_X` and `CLR_ST_GEOG_Y` are not pushed** — *not available; recorded so nobody looks again.*
  They look like `c.location.coordinates[0]` and `[1]` and are only that for a `Point`. Nothing
  declares a path's shape, and over a `Polygon` the service would return a ring array where the
  in-process answer throws — a wrong answer in place of an error, which is the trade this adapter
  refuses everywhere else.
- **A pushed spatial predicate cannot be rechecked in process** — *open; where it reads a ring as the
  service does, the package now agrees with the service closely, not exactly: to six significant
  digits at the widest gap measured.*
  `CosmosFilterSplitRule` pushes a weakened predicate and rechecks the original above, which needs an
  in-process answer that agrees with the service.
  `ST_DISTANCE` beside `CLR_ST_GEOG_DISTANCE`, the same pairs, measured on the emulator at
  `Apache.Calcite.Geography` 2.0.1-pre.282 (the emulator reproduces every printed digit of the
  account's figures):

  | pair | service | in process | apart |
  | --- | --- | --- | --- |
  | equator, 1° east | 111319.490736 | 111319.490793 | 57 µm |
  | equator, 1° north | 110574.388493 | 110574.388558 | 65 µm |
  | 47°N, short hop | 1342.143313 | 1342.143308 | 5 µm |
  | 80°N, 1° east | 19393.246802 | 19393.246801 | under 1 µm |
  | antimeridian | 21927.872478 | 21927.872478 | under 1 µm |
  | near the pole | 22338.795683 | 22338.795683 | under 1 µm |
  | continental | 1544278.966766 | 1544278.964774 | 2 mm |

  Both measure on the WGS84 ellipsoid: the package's distances moved there from a sphere in
  calcite-dotnet's [#91](https://github.com/ikvmnet/calcite-dotnet/pull/91), which closed
  [#90](https://github.com/ikvmnet/calcite-dotnet/issues/90). And both draw the edge between two
  vertices as a great-circle arc, not a geodesic, measured on the emulator. Over an edge between
  vertices at 45°N, 60°W and 60°E, where the great-circle arc and the geodesic are 4.4 km apart at the
  middle, the service's inside-outside boundary sits within 40 nm of the great circle. That held at two
  longitudes and on a short edge too. All 136 true-false answers from `ST_WITHIN` and `ST_INTERSECTS`
  across 34 points, each against a line and a box wound counter-clockwise, matched the package's.
  Distances from a point to a line agree to 0.2 mm within 5 km of the edge, and to about a centimetre
  at 1,100 km. From a point to a polygon whose ring both read alike, the widest gap measured was
  4.75 m: from `POINT(90 0)` to the southern cap in the winding measurement below, the service measures
  1,851,843.776 m and the package 1,851,848.526 m.

  The two agree closely, not exactly, and a recheck would discard a row whose distance sits within
  that margin of the threshold. So spatial predicates still push exactly or not at all. Allowing a
  recheck means deciding that 4.75 m at 1,850 km is close enough, and settling the ring first: a
  recheck would read a ring as the package does, which for an outer ring with more than half the earth
  on its left is not the region the service chose its rows by (below). Nothing asks for that yet.

  The first measurement, against the account, also settled the boundary: the service's comparison is
  exact, `<=` matching at the distance it reports and `<` not, so rendering `CLR_ST_GEOG_DWITHIN` as
  `<=` is right rather than an inference from PostGIS.
- **`CLR_ST_GEOG_ISVALID` disagrees with the service on two shapes** — *one is the geography
  package's, filed as [calcite-dotnet#200](https://github.com/ikvmnet/calcite-dotnet/issues/200); the
  other is this adapter's own trade.* Measured on the emulator beside `ST_ISVALID`, across twelve
  shapes:
  - **A line between two antipodal points**, `LINESTRING(0 0, 180 0)`: the service says invalid ("an
    edge … with antipodal endpoints is invalid"), and the package says valid. That is the package's
    defect: no single shortest path joins two antipodal points, so the line is not one shape. S2's
    `S2Polyline.isValid()` rejects antipodal neighbours only by exact equality with the negation, which
    rounding decides: a vertex built from 180° carries `sin(π)` = 1.2e-16, so this line passes, while
    `LINESTRING(30 0, -150 0)` fails. Of 180 such lines, each from a whole-degree longitude to its
    antipode, 22 fail and 158 pass, the same at 0°, 10° and 45° of latitude. Both polygons tried with
    such an edge passed, one of them built on the edge of `LINESTRING(30 0, -150 0)`, since S2's Java
    library at 2.0.0, which the package uses, checks no ring for one; the service was not asked about
    either.
  - **A polygon whose ring is not closed**: the service says invalid, and the package's GeoJSON reader
    throws before the function runs. GeoJSON requires a ring to be closed, so the reader is right to
    refuse it. The difference is this adapter's: over a stored shape it sends the property to the
    service rather than reading it, so the service answers where the reader would fail.

  The other ten agree. The call pushes over a stored shape, so there a query gets the service's answer;
  over a computed shape it gets the package's. Over a stored ring that is not closed, a pushed query
  therefore answers where one run in process would fail, unless it also selects the shape as a
  geometry, which is read back through the package's reader.
- **The geography package reads a polygon's ring by its size, the service by its winding** —
  *measured; this adapter's to close, not built.* The service reads a ring as the region on its left. The
  package's `S2Geographies.ToLoop` calls `loop.normalize()`, which reads every ring as the smaller
  region it encloses, however it is wound. Measured on the emulator at
  `Apache.Calcite.Geography` 2.0.1-pre.282, on containers with no spatial index (the emulator kept none
  of those asked for), over a box from 10°W to 10°E and 20°N to 40°N and a ring through three points on
  10°S, each wound both ways:

  | ring | the service reads | its `ST_AREA` | the package reads | its area |
  | --- | --- | --- | --- | --- |
  | the box, counter-clockwise | the box | 4.267e12 m² | the box | 4.267e12 m² |
  | the box, clockwise | everything outside the box | 5.058e14 m² | the box | 4.267e12 m² |
  | 10°S, the northern side on its left | the northern region | 3.259e14 m² | the southern cap | 1.839e14 m² |
  | 10°S, the southern side on its left | the southern cap | 1.842e14 m² | the southern cap | 1.839e14 m² |

  The southern cap's two areas differ by 0.15%, though all six points answer alike for it.

  The service read each ring the same way as a projection over the stored polygon with the point a
  literal, and as a filter over stored points with the polygon a literal. Of 100 true-false answers —
  `ST_WITHIN` and `ST_INTERSECTS` in those two forms for six points, and `ST_ISVALID` of the four
  rings — 48 disagree with the package's, every one over the clockwise box or the ring with the northern
  side on its left, and every one at a point 963 km or more from the ring. Distances split with them:
  from `POINT(0 30)`, inside the box, to the clockwise box the service measures 963,627 m and the
  package 0. Nothing calls any of the four invalid: `ST_ISVALID`, `ST_ISVALIDDETAILED` and the
  package's `IsValid` all answer valid.

  A user sees the same query keep opposite rows pushed and in process.
  `CLR_ST_GEOG_WITHIN` of a stored point in the clockwise box, written as a literal, pushes as
  `ST_WITHIN(c.point, {…})` and keeps the five points outside the box; with the pushdown rules
  excluded, evaluated in process, it keeps the one point inside. Through a connection the constant is
  folded to a JTS polygon while planning, and `CosmosJson.ToGeoJsonValue` writes it back in the same
  ring order, so that too pushes and keeps the five.

  The package's reading is the common one. Read from their own documentation and source, MySQL,
  Snowflake, Sedona, s2geography and MongoDB read the smaller region by default, as BigQuery's WKT and
  WKB functions do, several of them with an opt-in mode that reads the winding instead, and PostGIS
  does in practice. S2 itself reads a loop by its winding, and the package normalizes each loop to the
  smaller region, as s2geography does unless asked not to. SQL Server reads the winding, as the service
  does, and so does BigQuery in what it loads from files or a stream, while it reads GeoJSON's region
  off the flat map; Oracle calls a ring wound clockwise invalid. So the gap is this adapter's to close.
  A ring it writes into a statement, as a literal or a bound parameter, can be written in the order
  that makes the service read the region the package reads. A predicate over a stored polygon, or a
  distance to one selected or sorted by, can push only where the service's reading is shown to be the
  smaller region, and runs in process otherwise. Neither is built: this adapter sends each ring as it
  was written and rewrites none. Until then, a user avoids it by winding each outer ring
  counter-clockwise and keeping each polygon smaller than a hemisphere, the one form both read alike
  for a polygon of one ring (how the two read a polygon with a hole was not measured); the manual's
  18.9 says so.
- **A stored shape the service does not measure is null there** — *small, a wrong answer; on `main`, and decided by the
  run that measures the geography renames, the crossing's `PR 6`.* Over a `MultiPoint`, a `MultiLineString`, a
  `GeometryCollection`, a `Feature`, a ring that crosses itself, coordinates out of range or a line of one repeated
  point, a distance, `WITHIN`, `INTERSECTS` and `DWITHIN` are null on the emulator, where Calcite computes each: so a
  `COUNT` of one passes the document over, and its `IS NULL` keeps it. So are they over a shape of no coordinates, a
  point of one, an empty collection, a `FeatureCollection` and a line between antipodes, where `NOT INTERSECTS` drops
  what Calcite keeps. `ISVALID` is false over the first four and these, where Calcite's is true, and `GEOMETRYTYPE` of a
  `Feature` is `FEATURE` and of a `FeatureCollection` `FEATURECOLLECTION`, where Calcite's is its geometry's and
  `GEOMETRYCOLLECTION`, so `= 'POINT'` drops one of a point. Nothing declares which shapes a path holds, so the
  functions are sent over them all.
- **A mixed expression is not refused** — *not available; recorded so nobody looks again.* There is no
  `GEOGRAPHY` type — a geography and a geometry are the same type carried by the same class — so
  `CLR_ST_GEOG_DISTANCE(ST_BUFFER(g, 0.1), h)` buffers in degrees, measures in metres, and both halves run.
  Nothing in this adapter can see the difference, and the type that would show it cannot exist while
  `SqlTypeName` is closed. See `DESIGN.md`.
- **A geometry cannot be an `ORDER BY` key at the service** — *not available; recorded so nobody looks
  again.* Cosmos orders by a document path and a geometry is not an orderable value, so a query asking
  for one sorts in process over whatever the scan returns.

### Subqueries

- **`EXISTS` over an item-scoped subquery** — *large.* `EXISTS (SELECT VALUE t FROM t IN c.tags WHERE …)`
  is a semi-join over a nested array. Today the only route to a nested array is `Unnest`, which
  cross-products the document with it and de-duplicates above — the wrong shape and the wrong cost for
  an existence test.
- **Scalar and multi-value subqueries** — *medium.* Item-scoped only; there are no derived tables. The
  correlated forms are what `ARRAY(SELECT …)` and `IN (SELECT …)` need.

### Scalar functions still to map

- **The trigonometric functions, `RADIANS`, `LOG10` and `POWER` part from Calcite's in the last digit** — *small;
  decided by the run that measures the renames, the crossing's `PR 6`.* On the emulator `TAN(7)` is 0.8714479827243188
  where Calcite's is 0.8714479827243187, and `LOG10(0.1)` is -1 where Calcite's is -0.9999999999999998; `SIN`, `COS`,
  `COT`, `ATAN2`, `RADIANS` and `POWER` part so over some values too, and Azure's are not measured. Each is sent where it
  is selected, and in a comparison with a double the graph does not read, so `TAN(n) = 0.8714479827243187E0` loses the
  row Calcite keeps and `<>` keeps the one it drops. The run says which of them a comparison may name.
- **BigQuery's subscripts are computed in process** — *small, and it waits on facts about array elements.*
  `OFFSET`, `ORDINAL`, `SAFE_OFFSET` and `SAFE_ORDINAL` each raise where the service's path reads undefined: over a
  value that is not an array, `OFFSET` and `ORDINAL` past either end, and `SAFE_OFFSET` at the array's length and one
  past it (`DESIGN.md`, *An item is read at its own base, and an array only out of a fragment*). The service's
  subscript, the index less the operator's own offset, answers as Calcite does wherever the value is proved an array
  and the index within it, which the crossing records as each one's candidate under that caveat. Proving it needs the
  element facts of section 6 (*Facts about array elements*) and a fact of an array's length.
- **MySQL's `CONCAT` of one or two operands fails in process** — *small, a failure of the CLR runtime's compilation;
  on `main`.* The CLR runtime does not compile Calcite's body for it (*No coercion operator is defined between types
  'System.String' and 'System.String[]'*), so Calcite's own plan fails wherever the call is computed. The Production plan
  sends the two-operand form, `CONCAT(c.s, c.t)`, compared, tested for null or selected, and such a statement answers
  where Calcite fails; the emulator's plan sends neither form, and the Production plan sends no one-operand form, so the
  statement fails there as Calcite's does. Measured on the emulator at build 465. The fix is in that compilation.
- **A member of an array's element answers where Calcite fails over an element that is no object** — *small, an
  answer where Calcite fails; on `main`.* Over `UNNEST(JSON_QUERY(c."DOC", '$.lines' RETURNING ANY ARRAY)) AS e(v)`,
  a member compared by `=` or `IN` with text that spells no number or boolean, `CAST(e.v['sku'] AS VARCHAR) = 'x'`,
  and a null test of it are sent as `t0.sku`, which reads nothing over an element that is a string, a number, a
  boolean or an array, where Calcite's subscript fails (`NoSuchFieldException`); over an object both answer alike.
  A `VARIANT` box of the member, `CAST(e.v['sku'] AS VARIANT)`, compared by `=`, `<>` or `IN` with a box, and its null
  test, are sent as `t0.sku` too, where Calcite fails over every element, objects included (*Unexpected type ANY*).
  Any other comparison of the member is computed in process and fails as Calcite does. Measured on the emulator at
  build 465. The fix sends the member only where every element is proved an object (section 6, *Facts about array
  elements*), and computes it in process otherwise; the box's comparisons and its null test are computed in process
  wherever they stand, where they fail as Calcite does.
- **An item of a `JSON_QUERY` typed `ANY` reads the member's path, where Calcite fails over a member of another kind** —
  *small, an answer where Calcite fails; on `main`, and the fix is a reading of the item's raise.* Calcite's item by
  name fails over a member that is a scalar or an array (`NoSuchFieldException`, `IndexOutOfRangeException`), and by
  index over one that is a scalar (*Field name cannot be null*). The adapter resolves an item over a `JSON_QUERY` typed
  `ANY`, and an item of one, to the member's path: `JSON_QUERY(c."DOC", '$.o' RETURNING ANY)['n']['x'] IS NOT NULL`
  sends `(IS_DEFINED(c.o.n.x) AND NOT IS_NULL(c.o.n.x))`, a comparison of it sends the member's presence or the member,
  and so does one through an inner `DISTINCT` or grouping. Measured on the emulator at build 478 under both targets, 182
  statements: over documents of every kind, 47 answer where Calcite fails over some of them, which refines the failure,
  and none answers otherwise where Calcite answers; over a container whose declaration makes `o.n` a string and `v` an
  array, 47 of 91 answer where Calcite fails over every document, where they must fail as Calcite does. The fix reads
  the item over a `JSON_QUERY` typed `ANY`, and over an item of one, by the measured raise; proves its null test, and
  the presence a comparison sends, only where the member is shown to be an object (an array for an index), and leaves it
  to Calcite otherwise, so that it fails as Calcite's own plan does; and adds cells for a nested item over each class to
  `CosmosDifferentialTests.EveryAccessorOfAStatementAnswersAsCalcites`.
  `CosmosDifferentialTests.EveryRecordedReadingStillPartsFromCalcite` holds 8 of them until then.
- **`StringToArray` over `JSON_QUERY` is read as the path wherever a path is read** — *small, and the fix lands when the
  graph reads the service-only calls itself.* Over a `JSON_QUERY` read as text, the composition is the path's array
  where the path holds one, and null over a scalar, where `JSON_QUERY` is null
  (`Calcite.JsonQueryAnswersStructureOnly`), and over an object, whose text the service's `StringToArray` reads as
  undefined (measured on the emulator). Path resolution elides it to the path wherever a path is read, a null test, a
  member and an accessor over it, so `StringToArray(JSON_QUERY(c."DOC", '$.tags')) IS NOT NULL` sends
  `(IS_DEFINED(c.tags) AND NOT IS_NULL(c.tags))`, which keeps a document whose `tags` holds a scalar or an object, and
  `IS NULL` drops it (`CosmosPredicateLoaderTests.StringToArrayOverATextIsNoPath` records the reading); and a member of
  it, `StringToArray(JSON_QUERY(c."DOC", '$.tags'))['k'] = 'x'`, sends `(c.tags.k = @p0)`, which keeps a document whose
  `tags` is the object `{"k":"x"}`. Selected, under `CARDINALITY` or subscripted with `[1]`, it fails with *has no
  in-process body*. The fix is a row saying where the composition is the path's array, read by the graph, so that its
  `IS NOT NULL` holds only over an array.
- **A service function over a `JSON_QUERY` returning an array reads the path's value in a filter** — *small, and the
  fix lands when the graph reads the service-only calls itself.* `ToString`, `StringToNumber`, `StringToBoolean`,
  `StringToObject`, `StringToArray` and `ObjectToArray` over `JSON_QUERY(… RETURNING … ARRAY)` are written over the
  accessor's guarded reading in a projection, `(IS_ARRAY(c.tags) ? c.tags : null)`, and over the value at the path in a
  filter, `c.tags`. Calcite's accessor is null over a scalar rather than raising, so the two part there. Measured on the
  emulator, the filter of each `StringTo…` function keeps a document whose `tags` holds a string the function parses,
  `'["a"]'` for `StringToArray`, where the selected value is null, and `ToString`'s drops an absent `tags`, whose
  operand Calcite reads as null and the function as `'null'`.
- **A `JSON_QUERY` returning an array or a map is read as the path, where Calcite fails over the other structure** —
  *small, an answer where Calcite fails; on `main`, and the fix is a reading of the cast's raise.* Calcite casts the
  structure its reader built to the type the `RETURNING` names, so every `RETURNING … ARRAY` fails over an object at
  the path and every `RETURNING MAP` over an array. The adapter reads both as the path
  (`Calcite.JsonQueryAnswersStructureOnly`; `CosmosRexShapes.IsConvertingJsonQuery` counts neither as converting): the
  null test is sent as `(IS_ARRAY(c.a) OR IS_OBJECT(c.a))`, the plain `JSON_QUERY`'s, the facts graph's loader reading
  the call with its `RETURNING` type unread, but in a value an array's or a multiset's is the column's guard,
  `IS_ARRAY(c.a)`, false over an object; `CARDINALITY` as `ARRAY_LENGTH(c.a)`, the selected array as `(IS_ARRAY(c.a) ?
  c.a : null)`, null over an object, and a traversal as `JOIN t0 IN c.a`. The null test of either's `VARIANT` box is
  computed in process. Measured on the emulator at build 478 under both targets, 274 statements: over documents of
  every kind, 97 answer where Calcite fails over some of them, which refines the failure, and none answers otherwise
  where Calcite answers; over a container whose declaration makes `a` an object and `o` an array, 114 of 137 answer
  where Calcite fails over every document, where they must fail as Calcite does. The fix reads a `JSON_QUERY`
  returning a collection as the array, raising over an object, and one returning a map as the object, raising over an
  array, a reading of its own measured as a row beside `Calcite.JsonQueryAnswersStructureOnly`; sends the null test,
  `CARDINALITY`, a selected column and a traversal only where the path is proved to hold no object (no array for a
  map), and leaves them to Calcite otherwise, counting those types as converting wherever the path is not proved until
  the reading exists; and adds cells for an object and an array to
  `CosmosDifferentialTests.EveryAccessorOfAStatementAnswersAsCalcites`.
  `CosmosDifferentialTests.EveryRecordedReadingStillPartsFromCalcite` holds 12 of them until then.
- **`ILIKE` and `NOT ILIKE` are computed in process** — *small, a measurement.* Each matches an ASCII letter without
  regard to case and every other character exactly, and the translator's `LIKE` writer is reached for `LIKE` alone
  (`DESIGN.md`, *A pattern and an aggregate are known by their operators*). The service's case-insensitive
  `STARTSWITH`, `ENDSWITH` and `CONTAINS` would stand for a pattern of one affix over strings whose letters are ASCII,
  where the two ignore case alike (`Service.CaseMappingIsSimple`); beyond ASCII the service's is measured only over
  U+00DF, U+FB00 and U+212A, which it leaves as they are, and Calcite's regards case. In process at the running build,
  Calcite's `ILIKE 'é'` does not keep `É`, `'i%'` keeps `I` and not `İ` (U+0130), and `'k%'` does not keep the Kelvin
  sign (U+212A). The crossing records the prefix's shape alone, `STARTSWITH(x, 'p', true)`, as a candidate under that
  caveat.
- **Temporal is what is left**, and its blocker is a declared representation rather than a
  translation — see below.
- **A cast of a numeric literal renders**, which is what lets a comparison against a function
  returning a double push: `VECTORDISTANCE(…) < 0.5` coerces the literal and arrives as
  `CAST(0.5):DOUBLE`, and declining the cast declined the predicate. A cast over a *document
  value* is refused as it always was — see `DESIGN.md` under *Casts over document values*, whose
  argument this does not touch.
- **Whether `ENDSWITH` and `CONTAINS` cost what `LIKE` costs is unmeasured** — *small, a measurement.*
  Since the switch (h15) S proposes a `LIKE` as every test that says its pattern and sends the cheapest by `Priced`'s
  weights, the narrowest first, as `AffixPattern.Written` chose in C# until review 3: `LIKE '%abc'` is `ENDSWITH` and `LIKE '%abc%'` Cosmos's
  own `CONTAINS(str, substr [, ignoreCase])`, which is genuine substring matching and is also what BigQuery's
  `CONTAINS_SUBSTR` wants, where the path is proved as each asks. The same rows either way; whether the named function
  is priced differently by the service was never measured, and the `IN`/`BETWEEN` measurement below is the standing
  warning that a native spelling often is not. A measurement of the three spellings' RU over one container sets the
  weights from what it reads. The case-*insensitive* forms are a different question: `UPPER(x) LIKE '%abc%'` has no
  `LIKE` spelling at the service, and since the switch a filter sends it as `CONTAINS(UPPER(x), 'ABC')` where the fold
  is proved, the flag's `CONTAINS(x, 'ABC', true)` waiting on S's folded affix (*S's generate mode has no folded
  affix*) — `DESIGN.md` under *A case fold under `LIKE`*, which also records the ASCII line the fold stops at and why.
  Two things measured while writing this down. SQL's own `CONTAINS` is **not** a candidate: it is the
  period operator, and `c."id" CONTAINS 'steel'` fails to validate, so there is no user-facing query
  to accelerate — `CONTAINS_SUBSTR` from the BigQuery library and `LIKE '%…%'` are the reachable
  spellings. And Calcite's one full text precedent is a loose end rather than a pattern to copy: the
  Elasticsearch adapter maps `SqlStdOperatorTable.CONTAINS` onto an ES `match` query
  ([CALCITE-3437](https://issues.apache.org/jira/browse/CALCITE-3437), 1.22.0) — the period operator,
  reused for text — with no tests, no mention in that adapter's documentation, and, per the above, no
  way to reach it from SQL.
- **Currently declined, admissible with work** — `SUBSTRING` without a length (`LENGTH(s)` supplies
  it); `LIKE` with `ESCAPE`, and a bracket-escaping rewrite that would lift the bracket-pattern
  decline (Cosmos `LIKE` reads `[…]` as a character range where SQL does not — measured, and why
  bracket and computed patterns are refused); `TRIM` of a non-space character and `TRUNCATE` to
  decimal places, both needing Cosmos's two-argument arity **verified** first. `IS TRUE` and its
  family are written over a stored boolean since #181 — `DESIGN.md` under *A cast to a boolean is the
  stored boolean* — and remain declined over anything else, an arbitrary expression's undefined
  arising where a test written at the path cannot see it. `JSON_VALUE(…, RETURNING BOOLEAN)` is the
  nearest candidate to take next: it asserts a boolean rather than parsing one, so it needs no
  declaration to be the stored value, and nothing has asked.

#### Every operator against the published list

What is left to map is a data file, not a list kept here. `Sql/cosmos-functions.tsv` is the list of functions and
operators Cosmos publishes, and `Sql/operator-crossing.tsv` has a row for each Cosmos form that could stand for an
operator Calcite computes in process, with where a review found it holds over only part of what the operator takes and
the pull request that measures it, or one row saying that neither a rule nor a review found one (`DESIGN.md`, *An
operator is known by what it is, and what Cosmos offers for it*). A function the service has and Calcite has no expression
for says so in its own row. No row is a measurement, and nothing is built from one before the service's side is measured:
a native spelling that looks cheaper often is not, as `IN` and `BETWEEN` show under *Clause-level*. Three things need more
than their rows say.

- **The boolean aggregates are computed in process** — *small.* `EVERY`, `SOME` and the libraries' `BOOL_AND`, `BOOL_OR`,
  `BOOLAND_AGG`, `BOOLOR_AGG`, `LOGICAL_AND` and `LOGICAL_OR` share `MIN`'s and `MAX`'s kinds, and the aggregate rule
  admits a call by its operator (`DESIGN.md`, *A pattern and an aggregate are known by their operators*). Calcite
  computes each as the `MIN` or `MAX` of the boolean, with the implementor it gives those two, and the service's `MIN`
  and `MAX` of a boolean are sent where the facts prove them Calcite's (`CosmosServiceOrder.Extreme`), so what is left
  is reading the eight as those two by their operators. The crossing also records a rewrite as the extreme of a choice,
  which holds only where the operand is never null or absent: the service's `IIF` reads either as false
  (`Service.TernaryTakesThenOnTrueAlone`), where Calcite's aggregate skips it.
- **An array literal does not render** — *small, and it blocks a family.* `ARRAY['x','y']` declines, measured, so
  `ARRAY_CONCAT(<path>, ARRAY[…])`, `SETINTERSECT`, `SETUNION` and an `ARRAY_CONTAINS` against a constant set all decline
  for the operand rather than for themselves. Cosmos writes one as JSON, `["x","y"]`, so this is a rendering and a null
  question and nothing more.
- **A call only the service computes fails its statement beneath an `OR`, a `NOT` or a `CASE` the service is not sent
  whole** — *medium.* Calcite has no body for the call, so nothing computes it once any part beside it stays in process.
  The census reads one conjunct of that shape across its corpora: the widest disjunction of the planner's corpus
  (`Composite.WideDisjunction`), which puts `FULLTEXTCONTAINS` and `REGEXMATCH` beside an `IN` over a subquery. That is
  an over-count, not an under-count, since the rendering graph reads no conjunct holding such a call and so proves none
  of them exact. The fix is for the service to compute the call as a column and Calcite the rest over it, once the graph
  decides such a conjunct.

### What the completeness probe owes — *small each, and the snapshot keeps the list from growing unseen*

`OperatorCompletenessTests` lists each operator it builds no admitted call of as "probe owed", with the reason, in
`Tests/Coverage/operator-decisions.tsv` (`DESIGN.md`, *An operator is known by what it is*). A sample is a call its
operator's own checker admits, so an operator whose checker refuses every profile is owed rather than placed over values
it does not take. What it owes:

- **Which types meet in a call.** The gate gives an operand every type its operator's checker admits, one operand varied
  at a time, so two operands that both take an unusual type together are placed only where one profile gives both it; and
  a scalar call reads the field of type `ANY`, which a checker admits to every family, only where no family is stated.
- **The arities past an operator's two smallest** hold one call a reading. `LEAST` and `GREATEST` become a choice that
  doubles with each operand, so every type at ten operands takes hours, and Calcite's simplifier overflows the stack,
  which ends the process, over a text literal compared with two numbers or more, as `DECODE('x', 1, 2, 3, 4, 5) = 5`
  does with no adapter in it.
- **Calls of 109 operators.** 30 take no operand count from 0 to 10 that the probe tries: `IN`, `NOT IN` and the
  twelve quantified comparisons, which Calcite builds over a subquery or a list, `TABLE`, `VALUES`, `ESCAPE`, `CALL`,
  `NEW`, `NEXT_VALUE`, `CURRENT_VALUE`, the five pattern operators, the two polygon constructors, whose counts start
  past 10, and Druid's `IN` and `NOT IN`. 10 state no operand families and no profile builds them: `DOT`, `COLON`,
  `$SLICE`, `$SCALAR_QUERY`, the three query constructors, SQL Server's `CONVERT`, `Reinterpret` and
  `MAP_FROM_ENTRIES`. 64 refuse every profile over the row's values: the six set operators, which Calcite builds as no
  Rex call; the six multiset operators, `MEMBER OF`, the two `SUBMULTISET OF`s and `$ELEMENT_SLICE`, over a multiset;
  the seven period predicates, `OVERLAPS`, `CONTAINS`, `PRECEDES`, `SUCCEEDS`, their `IMMEDIATELY` forms and `EQUALS`,
  over a period; the twelve grouping and table functions of `TUMBLE`, `HOP` and `SESSION`; BigQuery's thirteen datetime
  functions, `DATE_ADD`, `DATE_SUB`, `TIME_ADD`, `TIME_SUB`, `TIMESTAMP_ADD`, `TIMESTAMP_SUB`, `DATETIME_ADD`,
  `DATETIME_SUB`, the four `_TRUNC`s and `FORMAT_TIMESTAMP`, over an interval, a time unit or a timestamp with a local
  time zone; the eight that take a time unit, `TIMESTAMPADD`, `TIMESTAMPDIFF`, `DATEADD`, `DATEDIFF`, `DATE_DIFF`,
  `TIME_DIFF`, `DATETIME_DIFF` and `TIMESTAMP_DIFF`; `MAP_CONTAINS_KEY`, over a map; `CODE_POINTS_TO_BYTES` and
  `CODE_POINTS_TO_STRING`, over an integer array; `M2X`, over a measure; and four aggregates that type over none of the
  row's fields, `PERCENTILE_CONT`, `PERCENTILE_DISC`, `AGGREGATE` and `LITERAL_AGG`. 5 need an
  operand of a family the probe holds no value of, an interval (the datetime `+`, `INTERVAL`) or a map (`MAP_ENTRIES`,
  `MAP_KEYS`, `MAP_VALUES`). The intervals, time units, periods, local-time-zone timestamps, integer arrays, maps and
  multisets are the profiles the pull request that builds every profile adds; an operator whose convertlet never hands
  Rex a scalar call, `DOT`, `COLON` and the set operators among them, is then classed as Calcite's, and one that needs a
  sequence stays owed, named.
- **Values of two readable types.** The probe's row holds a field, a literal and a parameter of every type the adapter
  reads but `MAP` and `MULTISET` (`OperatorProbe.Owed`), whose profiles the pull request that reads maps and multisets
  brings; `OperatorCompletenessTests.TheProbesTypesAreTheReadableTypes` fails on any other type the reader gains.
- **A lookup join's key.** The probe does not place a call as a lookup join's key, since the rule's key claim reads the
  join's other side. The census records each lookup join's key equality as the rule told it of the join it converted:
  rechecked where the restriction is sent, and computed in Calcite, with why, where the rule declined the join.
- **The window functions** are recorded as computed in Calcite, since the adapter has no window node, and are placed
  nowhere.
- **The provider's padded list, planned as a connection plans it.** The census's pull-request pass plans the provider
  corpus through the planner harness, which holds no in-process rule for a union or for values, so the list padded to
  twenty cast parameters, which Calcite turns into a join with a union of one-row values, is recorded as failing to
  plan, over the view and over the document. A connection plans it, as a lookup join over the view and as an in-process
  semi-join over the document, and the census writer's gate-size table, which explains the corpus through a connection
  too, records that. The harness is the one the digests plan through, so it gains those rules where the digests may
  move.

### Temporal — *large, and the representation is discovered rather than stated*

Cosmos has `DateTimeAdd`, `DateTimeDiff`, `DateTimePart`, `DateTimeBin` and tick conversions; Calcite
has `EXTRACT`, `TIMESTAMPADD`, `TIMESTAMPDIFF`. The mapping is mechanical and the representation is
not: a date is an ISO string or an epoch number by application convention, and `_ts` is the only value
whose encoding the service defines. Pushing a temporal function down means knowing what the column
*is*, and nothing in the row model says. `_ts` is reachable without answering that, and so is
`GETCURRENTDATETIME`, which reads no stored value. The crossing's rows over a declared stored form are
each a rewrite under that condition, as the comparison's and the sort's are: `CosmosTemporalForms` holds
the condition, and `CosmosStoredForms.RenderDateTime` writes a literal in the container's spelling. For the
rest the question goes to the service rather than to the caller: `IS_DATETIME` recognises an ISO 8601
string and `IS_NUMBER` an epoch, and where the parse check is too weak a shape check is constructible
out of `LENGTH` and `ENDSWITH` — measured, and written up under *Rewriting a typed comparison into one
the service can evaluate* below. Section 6 records why that is the route and not a declaration.

### Rewriting a typed comparison into one the service can evaluate

A family rather than an item, and it is written down because the same argument keeps being had one
function at a time. A comparison Cosmos cannot evaluate — `CAST(<path> AS UUID) = <literal>`,
`CAST(<path> AS TIMESTAMP) > <literal>` — can sometimes be rewritten into one it can, by rendering
both sides into a representation the service compares natively. The value is real: these are the
predicates a view over a container produces, and today every one of them reads whole documents.

**What makes a rewrite sound is not that the type has an unambiguous string form.** It is that the
*stored* string is in the form the literal renders to. Only one side is ours: the literal we render,
the document we do not. A UUID written `A1B2…`, unhyphenated, or brace-wrapped parses to the same
value and is string-equal to none of the others. That is the same objection `DESIGN.md` records under
*Casts over document values*, and it is why this is a family of arguments rather than one rule.

Two ways past it, and they are not interchangeable.

- **Enumerate the renderings, where the set is finite.** UUID qualifies: hyphenated or not, braced or
  not, and case, which Cosmos's `STRINGEQUALS(a, b, true)` collapses on its own. Four literals under
  an `OR` and the rewrite is an *equivalence* rather than an approximation. The criterion is
  finitely-many textual forms, which is narrower than "has a canonical form" and is what makes UUID
  the first candidate and `TIMESTAMP` not one.
- **Push weaker and recheck**, which needs no enumeration at all. `CosmosFilterSplitRule` already
  pushes a weakened conjunct and rechecks the original in process, so a rewrite only has to produce a
  *superset*. This is the general mechanism; what is missing is the table of supersets, not the rule.

**Measured, against an account, and it splits the idea in two.** A filter takes any computed
expression the service can evaluate; a sort takes a document path and almost nothing else.

| | |
| --- | --- |
| `WHERE DateTimeToTicks(c.v) > <n>` | accepted |
| `ORDER BY DateTimeToTicks(c.v)` | refused, 400, code 2206 |
| `ORDER BY IIF(…)` | refused, 400, code 2206 |
| `ORDER BY c.v` | accepted |
| `ORDER BY ST_DISTANCE(…)` | accepted — see *Geography* |

So the rewrite family below is a **filter** technique, and `ST_DISTANCE` in an `ORDER BY` is an
exception the service makes rather than a rule anything else can be read into. Two computed keys were
tried against it and both were refused with the same 2206 the cast column already gets.

**The vocabulary available to a rewrite is wide.** `IS_DEFINED`, `IS_ARRAY`, `IS_BOOL`, `IS_NULL`,
`IS_NUMBER`, `IS_INTEGER`, `IS_FINITE_NUMBER`, `IS_OBJECT`, `IS_PRIMITIVE`, `IS_STRING` and
`IS_DATETIME`; `IIF` for a conditional; the `DateTime*` family; and arithmetic. That is enough to
recover Calcite's meaning for most comparisons, inside a `WHERE`.

**Comparison is type-strict, and the type order is the service's own.** Measured over one path
holding a number, the string `"5"`, `"abc"`, a boolean, a null, an array, an object and nothing at
all: `v > 3` returns only the number, `v = 5` only the number, `v = '5'` only the string. Nothing is
coerced across types, so a pushed comparison does not silently widen — which is why the existing
numeric guard can *admit* non-numbers rather than needing to exclude them. `ORDER BY v` returns them
in the service's own order: absent, null, boolean, number, string, array, object. That order is
Cosmos's and not Calcite's, which is the standing reason a sort over a mixed path is not simply
pushed.

**`STRINGEQUALS` takes the third argument the UUID candidate needs**, measured:
`STRINGEQUALS(c.v, 'ABC', true)` matches a stored `"abc"`.

**`IS_DATETIME` is a parse check and not a shape check**, which is the thing to know before reaching
for it. Measured: `2024-01-01`, `2024-01-01T00:00:00Z`, `2024-01-01T00:00:00.500Z` and
`2024-01-01T00:00:00+00:00` all answer `true`; `"hello"` and a number answer `false`. It says a value
*is* a datetime, never that two values are written the same way, so it guards a comparison and does
not establish an order.

**A rewrite is a pair, and the second half is a guard.** The pushed form need not be the rewritten
comparison alone — extra conditions can be pushed alongside it to make the service's answer mean what
Calcite means. This adapter already does exactly that for numbers, and the shape is worth copying
rather than reinventing. `CosmosFilterSplitRule` renders a numeric comparison as

```
IS_DEFINED(x) AND (NOT IS_NUMBER(x) OR (x > bound - 1 AND x < bound + 1))
```

Note which way the guard runs. It does not *exclude* the values it cannot reason about, it **admits**
them — a non-number passes the pushed filter and is thrown out by the recheck above. Excluding them
would have made the pushed predicate a subset, and a subset drops rows the query should have returned.
Widening where you are unsure is what keeps it a superset, and a superset is the whole requirement.

So a rewrite is: a pushed comparison, plus whatever guard admits the rows it does not describe. For
the UUID case that is `NOT IS_STRING(x)` beside the `STRINGEQUALS` disjunction; for a temporal range,
`NOT IS_STRING(x)` beside the string comparison.

**Ordering is a different problem and does not get the escape hatch.** A wrong order under a `LIMIT`
returns the wrong rows, and re-sorting in process is what already happens, so a maybe-wrong pushed
sort buys nothing. It has to be guaranteed rather than approximated.

A normalising key cannot rescue it: `DateTimeToTicks` answers the same ticks for all three shapes of
one instant — the obvious way out — and `ORDER BY DateTimeToTicks(…)` is refused, measured.

**A guard can, and this is the part that took measuring.** A guard cannot make a doubtful row sort
correctly, because ordering is not a per-row question. What it can do is *restrict the sort to the
rows whose shape is known*, and the shape is checkable at the service rather than promised by a
caller. Measured, over one path holding five datetimes in three shapes, a non-date and a null:

```sql
WHERE IS_DATETIME(c.v) AND IS_STRING(c.v) AND LENGTH(c.v) = 20 AND ENDSWITH(c.v, 'Z')
ORDER BY c.v
```

selects exactly the fixed-shape values, excludes the fractional-precision one, the `+00:00` one, the
non-date and the null, and orders what remains chronologically — under a page and under `DESC` as
well. So `IS_DATETIME` being a parse check rather than a shape check is not the obstacle it looks
like: a shape check is *constructible* out of `LENGTH`, `ENDSWITH` and the type tests.

**What that leaves is a rule rather than a promise**, which is a much better place to be. The pushed
half is the guarded sort; the other half is `WHERE NOT (<guard>)`, read separately and merged in
process. Two things it has to get right: the complement is unbounded in principle, so a `LIMIT` cannot
simply be pushed with the guarded half and stopped — enough has to come from both sides before the
merge — and where nothing conforms it must degrade to what happens today rather than to nothing.
The shape is also not one shape: `LENGTH(c.v) = 20 AND ENDSWITH(c.v, 'Z')` is seconds-and-`Z`, and a
container written to a different fixed shape wants a different guard, which is an argument for the
guard being derived from a sample or an operand rather than hard-coded. There is no
disjunct that makes a sort right for rows whose shape you could not vouch for. The nearest thing
would be sorting the conforming rows at the service, reading the rest separately and merging the two
in process — which is a real technique, and a larger one than this item.

Where it can be guaranteed is ISO-8601 UTC, and the condition is sharper than it looks: lexicographic
order matches chronological order only if **every value shares one exact shape**. Mixed fractional
precision breaks it — `…T00:00:00.500Z` sorts before `…T00:00:00Z`, because `.` is 0x2E and `Z` is
0x5A — and so does `Z` against `+00:00`. So the promise is not "ISO-8601 UTC" but "one fixed
ISO-8601 UTC shape, for this path". Measured since, one shape is not enough through a parse either: a
fixed shape's pattern admits `…T24:00:00Z` and `…T23:60:00Z`, which the parse reads as the next
midnight, where their text sorts before it (*A lenient parse read as a reading*, below).

**That promise is much narrower than a type**, and worth separating from section 7 for exactly that
reason. Not *this column is a `TIMESTAMP`*, only *these strings share a shape*. An operand could
carry it without settling the typed-column question at all.

**And the mechanism is already built.** An uncast path sorts at the service today — it is why a page
ordered by a raw path reads a page while one ordered by a cast column reads everything, measured and
recorded in section 7. What does not push is the cast. So the change is one rewrite: drop an
order-preserving cast from a sort key, under that promise. Not a new sort pushdown; the existing one,
reached through a cast it currently refuses. Range predicates over the same shape are the easier
half — string comparisons, and those *do* have the recheck escape.

See *Temporal* above, whose prerequisite this is a narrower statement of.

#### Partly built, and the unbuilt part is named

**The sort was not merely unpushed — one spelling of it pushed unguarded, which was a wrong answer.**
`JSON_VALUE(doc, '$.at' RETURNING TIMESTAMP)` resolves to a path (`TryResolvePath` accepts a
two-or-more-operand accessor and the `RETURNING` flags are trailing operands nothing reads), so a sort
over one bound to the path and rendered as `ORDER BY c.at` — a lexicographic string sort the plan
believed was chronological. Measured, over a container declaring `at` present and a string and nothing
about its shape:

```
SELECT VALUE { "at": (IS_PRIMITIVE(c.at) ? c.at : null) } FROM items c ORDER BY c.at ASC
```

The .NET SDK's default serializer writes exactly the mixed path that breaks, so this was the common
case rather than the exotic one — see *Why the SDK writes an unsortable shape* below.
`CosmosSort.OrderIsLexical` now gates it on `PreservesOrder`, and refuses where no container is in
hand. Two tests pin both directions.

**Built, with the ordering licensed:**

- **A UUID pattern is read as a shape rather than matched against a table.** The rows were generated
  across four axes and the product was eighty patterns — which was the wrong shape for the problem,
  because the axes a UUID pattern varies along do not close. `[1-5]` is what a schema written against
  RFC 4122 pins and is the commonest spelling published; `[8-9a-b]` is the variant as ranges;
  `[0-9abcdef]` is the hex class spelled out; a v7 container within a known epoch pins a prefix. None
  was a row, and an unrecognised pattern states **nothing**, so each lost the path its *equality* as
  well as its order and every comparison against it read whole documents.
  `CosmosUuidForms.Recognise` decides the shape instead — 32 nibble slots, hyphens at four fixed
  positions, anchored, every slot a set of hex digits — and the confinement the signed comparison
  needs is read off slots 1 and 17 rather than matched. An alternation is a **union** of its branches,
  which derives the nil-UUID rule that was written by hand, in any of the four ways its anchors can be
  spelled. A class range is read over **code points**, which is the trap rather than the spelling:
  `[8-f]` spans `0x38`–`0x66` and admits `@` and `A`–`F`, so it is refused, and so is `[0-;]`, which
  has no letter to give the case away. `DESIGN.md` carries the argument.
- **The brace and the hyphen are axes of the spelling**, so a brace-wrapped and a hyphenless UUID are
  forms of their own — sixteen in all, the product of brace, hyphen, case and confinement. Neither
  costs a relation: a character in the same place in every stored string never decides a comparison.
  What licensed them and refuses `urn:uuid:` and the parenthesised `(…)` spelling is the **reader**,
  measured — a projected `CAST(<path> AS UUID)` renders as the raw path, and
  `SqlFunctions.stringToUuid` takes all four shapes in either case and raises on those two. So both
  remain unclaimed although each is as canonical and as sortable as the four; claiming either means
  the projection rendering a transformation rather than the path.
- **`RenderUuid` refuses a literal outside a confined form's sign class**, and only where the answer
  can differ. The confined rows say lexical order *is* Calcite's order under the signed comparison,
  and the argument is that each half's sign is constant — across the container, which the literal is
  not in. Against a path confined to a first digit of `0`–`7`, `>` on a signed-negative literal is
  true of every document and lexically true of none. Under the unsigned default the sign decides
  nothing and nothing is refused, which is why the refusing branch has **no test**: it needs
  `calcite.uuid.unsigned.comparison` off before Calcite loads, which is a process rather than a test.
- **The temporal rows are generated rather than written out**, because what makes a shape usable is
  its *fixedness* and not which shape it is. The UUID rows were generated the same way and are not
  any more — see the entry above — because their axes do not close the way
  these do: a fraction has a width and a zone has a spelling, and there is nothing else to vary. Five spellings became
  seventy-seven, across four axes: fraction width (0–9 digits, seven being a tick and nine what a Java
  or Go writer produces), zero-offset spelling (`Z`, `+00:00`, absent), extended against basic format
  (`2024-01-15T12:30:00Z` against `20240115T123000Z`), and how much of the instant is stored at all —
  minute precision, a calendar date in either format, a year-month, and a clock with no date.
  `iso8601-utc-seconds`, `-milliseconds`, `-microseconds`, `-ticks` and `iso8601-date` keep their
  names; the rest are named systematically.
- **What is never generated is the shape that varies**, and that is the whole of the argument: a
  fraction of unstated width (`[0-9]{1,7}`, `[0-9]+`, or an optional group) and an offset not pinned
  to zero both admit a conforming document the order gets wrong. `AShapeThatVariesIsNotRecognised`
  pins all six spellings of that.
- **A clock with no date is recognised but not renderable.** Its lexical order *is* its chronological
  order, so a sort over one is sound; writing an instant into it would drop the date, so
  `RenderDateTime` answers null and the comparison stays in process. Recognition and renderability are
  separate questions and this is the row that shows it.
- **`Normalise` gained a fourth identity**: for an atom matching one character, `A{m}A{n}` and
  `A{m+n}` accept the same strings, and so do `A` and `A{1}`. That collapses the axis a date pattern
  varies along most — `\d\d\d\d-\d\d-\d\d` is as common as `\d{4}-\d{2}-\d{2}`. Only the counted
  quantifier merges; `?`, `*`, `+` and `{m,n}` all admit a range of widths, which is the one property
  these forms turn on, so an atom carrying one ends the run beside it.
- `CosmosTemporalForms.Render` — the instant analogue of `CosmosUuidForms.Render`, writing a literal in the
  path's own shape, driven by the same generated table. It **refuses a literal finer than the form**
  rather than truncating: against a seconds path, `> '…12:30:00.5'` truncated to `> '…12:30:00Z'`
  admits a stored `12:30:00Z` that is earlier than the literal. A coarser literal is written out in
  full and loses nothing.
- `CosmosFactRewriter.TryLowerInstant` — `=`, `<>`, `<`, `<=`, `>`, `>=` lowered to a string
  comparison. The flipped orientation reverses the operator, which is the case that would have been
  silently wrong rather than merely unpushed. Equality is gated on `PreservesEquality` and the rest on
  `PreservesOrder`. **Which expressions it reads has since been cut back, and the cut is the
  important part.** It took `CAST(<path> AS TIMESTAMP)` and `JSON_VALUE(…, RETURNING TIMESTAMP)`,
  neither of which Calcite can *evaluate* over an ISO-8601 instant — so the lowered comparison
  answered rows for a query that raises, which is a different query rather than a faster one. It now
  reads a cast only where `CosmosTemporalForms.EngineReads` says the engine performs it, a calendar
  date, and a parse never: `CosmosTemporalForms.ParsesExactly` answers `false` for every form since the
  parse was measured to read leniently (below). The `RETURNING` spelling is gone entirely.
- `CosmosFactRewriter.TryLowerUuid` — the same six over `CAST(<path> AS UUID)`, on the same two
  gates, **as of #142**. It took no operator and built an `EQUALS` before, which was right while the
  engine compared UUIDs as signed halves and an unconfined canonical form preserved equality alone;
  [CALCITE-7716](https://issues.apache.org/jira/browse/CALCITE-7716) made the comparison unsigned in
  1.43, so the range is licensed and is now written. A keyset-paginated `WHERE id > @last ORDER BY
  id FETCH NEXT n` is the shape that wants it, and the page beside it is the entry below. The
  reversal is pinned in two places, the rewriter's own test and the planning one, because it is the
  case that selects the complement rather than merely failing to push; and a range pins no partition,
  `CosmosPartitionKeyExtractor` reading an equality and nothing looser.
- **The `PARSE_` chain, at both sites — built, and declining every parse since the leniency below.**
  `CosmosTemporalParse` reads `PARSE_DATE(<format>, <path>)`, `PARSE_DATETIME`, `PARSE_TIME` and
  `PARSE_TIMESTAMP`; `CosmosTemporalForms` carries, per shape, the formats that read its canonical
  strings; and the two sites ask
  the same question — `TryLowerInstant` for a comparison, `CosmosProject.OrderingCandidateOf` with
  `IsOrderable` for a sort key. The sort needed a third thing that the entry below did not expect: the
  projection has to *render*, or there is no `CosmosProject` under the sort to record the binding on,
  and Calcite does not transpose a sort through a projection whose key is a function call the way it
  does through a cast. `CosmosRexTranslator.TryStoredInstantProjection` sent the guarded path down
  and left the conversion to the reader, which is the same move `TryStoredUuidProjection` makes, and
  declines every parse now.
- **And the format had to be measured, which turned up a wrong answer in `DESIGN.md` rather than a
  missing feature.** The entry below said a format that does not match "parses to null for every
  row". It does not. `yyyy-MM-dd'T'HH:mm:ss'Z'` — the spelling `DESIGN.md` recommended — reads
  January the 2nd at 03:04:05 as **April the 2nd at 03:00:05**, because Calcite's format model matches
  its elements without regard to case and takes the `mm` for a second month. A query written that way
  is already returning wrong rows in process; the adapter declines to push it, which leaves that
  answer where it is rather than replacing it with a different one.
  `CalciteTemporalParseMeasurementTests` runs every spelling the table lists against a sample of the
  shape it lists, and `CalciteTemporalLeniencyMeasurementTests` runs them over the strings that roll.
- **`CAST(<text> AS TIMESTAMP(p) FORMAT '<format>')` is the same chain (#170).** `CosmosTemporalParse`
  reads it with the operands the other way round, so both sites take it with no change of their own;
  the measurement runs every claimed spelling through the cast as well. It is the spelling a model
  view can hold, `PARSE_DATETIME` not validating under the default configuration views are analyzed
  with (ikvmnet/calcite-dotnet#189). A cast whose precision is below the digits its format reads is
  refused. The issue reported `.000` for every millisecond format; measured over a column, the cast
  keeps the fraction even into `TIMESTAMP(0)`, so the truncation it saw is downstream of the cast.
  Where exactly has not been traced. A finer precision does not open the wider shapes, measured:
  the default type system caps `TIMESTAMP` at 3, so `TIMESTAMP(6)` and up come back as `(3)`, and
  `FF4` through `FF9` read the digits as milliseconds exactly as `FF3` does (`.6789` is 6.789 s).
- **And the chain is withdrawn: measured over every string a form admits, no format reads its form one
  for one.** A temporal form is a run of digits per field, and every listed format reads a string of its
  own form whose field is past its range as the value its fields make once carried over (before 1582-10-15
  by the Julian calendar, the date that makes read as a proleptic Gregorian day, raising where there is
  none): `2016-12-31T24:00:00Z` and `…T23:60:00Z` are `2017-01-01T00:00:00Z`'s instant through
  `PARSE_DATETIME` and `CAST … AS TIMESTAMP FORMAT`, which raise over neither
  (`Calcite.ParsesReadTheirFieldsLeniently`, `CalciteTemporalLeniencyMeasurementTests`). An equality sent
  on the stored strings kept one of three such spellings where Calcite kept all three. `ParsesExactly`
  answers `false` for every form, so both sites and the projection decline a parse by that answer alone,
  and the formats stay for the measurement. `DESIGN.md` has the whole of what was measured, under *A fact
  says which relations it preserves*. The two times of day left `EngineTargets` on the same measurement,
  the `TIME` cast adding a clock's fields as they stand (`Calcite.TimeCastRollsAClocksFields`). And an
  accessor's `RETURNING` clause, which had been asking that table, was measured on its own:
  `RETURNING DATE`, `TIME` and `TIMESTAMP` raise over a string of every registered form
  (`Calcite.ReturningReadsNoStoredString`), so an accessor so typed over a declared calendar date or time
  of day, sent as the bare path, answered every row where the query raises. It asks
  `CosmosTemporalForms.ReturningReads` now, which no form answers, and is computed in process, and the
  order family reads such a column by the same answer.

**Not built, and each for a stated reason:**

- **A lenient parse read as a reading** — *large, future.* No comparison, sort or projection through a
  parse reaches the service, so every instant comparison is Calcite's over what the rest of the query
  sends, and the "changed since" refresh of #182 reads the whole container. What could recover them is
  the rendering graph reading the parse as a reading, with a measured profile of what each format reads
  of each form's strings, and proving a weaker comparison of the stored strings for the reader to
  recheck: a field carried over moves an instant by a bounded amount, at most a month back for a `00` and
  some years on for `99`, so a range of the stored strings wide enough to hold every spelling of the
  instants a comparison keeps exists. What the profile has to hold, measured: before 1582-10-15 a field
  is carried over by the Julian calendar and the date that makes read as a proleptic Gregorian day,
  raising where there is none, so 29 February of 0100 raises where that of 1900 rolls to 1 March, and a
  year before year one is counted by its year of the era, `0000-01-01` read as `0001-01-01` and
  `0000-00-00` as `0002-11-30`; what `CAST … AS TIMESTAMP FORMAT` reads before 1582-10-16,
  `PARSE_DATETIME` of a time the host's default time zone skips, at a daylight-saving change or any other
  change of its offset, and `PARSE_DATE` and `CAST … AS DATE FORMAT` of a date whose midnight it skips
  depend on that zone; and `PARSE_TIME` wraps at a day where the plain `TIME` cast does not.
  `Calcite.ParsesReadTheirFieldsLeniently` names no evaluator, so nothing reads a parse today.
- **The date cast's day zero** — *small, soundness; for filters with 3C's stored lowering, for projected
  conditions with 3D, and for the sort with the order family.* `CAST(<text> AS DATE)` and `AS TIMESTAMP` over
  `iso8601-date` read day `00` as the month before's last day, `2024-03-00` as 29 February and
  `0001-01-00` as 0000-12-31, which no canonical string spells, and raise over every other field out of
  range (`Calcite.DateCastReadsDayZeroAsTheMonthBefore`). The form's pattern admits day `00`, so `=`,
  `<>`, `<=` and `>` against a month's last day written on the stored strings lose or add a document:
  over `2024-02-29`, `2024-03-00` and `2024-03-01`, `= DATE '2024-02-29'` keeps the first two in Calcite
  and the first alone sent, sent `<>` and `>` keep the second where Calcite does not, and `<` and `>=`
  agree. A sort on the cast before another key orders the two spellings of 29 February apart where
  Calcite ties them: `CosmosServiceOrder.ReadConversion` reads the date form through the cast as exact,
  where at day `00` it spells a value two ways and so may stand only last. The rewrite writes the
  comparison against a literal (`CosmosFactRewriter.TryStoredInstant`), and a projected condition goes through
  the same rewrite. Against a parameter a plain cast is computed in process since 3B's switch where its conjunct
  is the rendering graph's (*A calendar date read through a cast and compared with a parameter is computed in
  process*), and the translator's stored slot still writes two cases: a `SAFE_CAST` or `TRY_CAST` of the stored
  date, which the loader reads as opaque, so its conjunct is the translator's; and a plain `DATE` or `TIMESTAMP`
  cast in a conjunct the translator keeps, beside a `UUID` cast compared with a parameter, or beside or within a
  term the loader reads as opaque and the translator writes, a `CASE` whose value is compared among them,
  `RenderingFamily.Owns` judging a conjunct whole. No input of 3B's census holds either. The plain cast beside
  the `UUID` arm goes when 3C's switch takes the arm (h26) and its range proves the cast, the rest when 3C
  deletes the writer (h27), and a projected condition's, which the slot writes too, with 3D. The proper fix
  writes each of the four as a range over two days' spellings, `= v` as `x >= v AND x < w` with `w` the next
  day's, which the probes measured to keep exactly Calcite's rows, and reads the sort's key
  as one that refines. It is not fixed in place because that takes a list of operators in C#, the decision the
  rendering graph is to make, and the sort's half is the order family's own change.

- **`ORDER BY CAST(<path> AS TIMESTAMP)` still does not push** — measured, `SELECT VALUE c FROM items
  c` under a `ClrCursorSort`. This is the cast-drop the paragraph above calls *the* change, and it
  is the one thing here that is not done. The range rewrite reaches it because a filter's predicate is
  rewritten before the split rule reads it; a sort key is not a predicate. The key is a *computed
  projection*, so `fields[index]` is null and the key is refused before its form is ever asked about.
  Licensing it means the implementor carrying a temporal binding per ordinal the way it already
  carries `SortableExpressions` — `CosmosProject.Implement` recording that ordinal *n* is the path
  `c.at` read as an instant — so that the rule and the implementation decide on the same binding. Note
  the spelling is less urgent than it looks: section 6 records that `CAST(<string> AS TIMESTAMP)`
  accepts only `yyyy-MM-dd HH:mm:ss` and *raises* on every ISO-8601 form a document stores, so the
  cast is the spelling that cannot work in process — **and neither can `RETURNING`, which this entry
  used to point at as the one that does.** Measured since: `JSON_VALUE(…, RETURNING TIMESTAMP)` raises
  for every string, the clause asserting the extracted type rather than converting to it and wanting
  a JSON number of epoch milliseconds. Both are refused now, and so is the parse this entry once
  pointed to, which reads leniently (above).
- **A space-separated instant is not recognised** — *small, and the obstacle is gone.*
  `2024-01-15 12:30:00Z` is as fixed as its `T` spelling and would sort as well — Python's
  `isoformat(sep=' ')` and a good many SQL exports write it. Matching the forms by spelling once
  stripped whitespace outside a class, which made the pattern indistinguishable from one with no
  separator and recognised a pattern carrying a significant space as the form without it — a wrong
  answer, `RenderUuid` writing a spelling the stored values do not have. The one reader of a pattern
  reads a space as the character ECMA-262 matches, and `TheSpellingsInTheWildAreRecognised` and
  `ASpaceTheRegistryDroppedIsAnotherLanguage` hold spaced patterns unrecognised. What is left is
  defining the space-separated forms; `ASpaceSeparatedInstantIsNotYetRecognised` is the row that flips.
  And measuring first what the plain cast reads of the form's strings whose fields are out of range,
  which the calendar date's cast turned out to read leniently at day `00` (*The date cast's day zero*).
- **`PARSE_TIMESTAMP` is recognised and pushes at neither site, for its type and for its parse** —
  *small, and two separate pieces of work.* It is the name a caller reaches for
  first and it reads a format exactly as `PARSE_DATETIME` does, measured. What it answers is
  `TIMESTAMP WITH LOCAL TIME ZONE`. For a comparison that means the other operand is a zone-less
  literal and the question is what the session's zone is, which no declared stored form answers —
  the internal representations happen to line up, and "happen to" is not an argument. For a sort it
  means `CosmosJson` has no reading for the type, so the projection cannot be sent down and there is
  nothing for the sort to stand on; adding the reading is a line, and it would change every
  `TIMESTAMP WITH LOCAL TIME ZONE` projection rather than only this one, so it is its own decision.
  `ParseTimestampIsRefusedForItsTypeRatherThanItsParse` is the row that would flip. Its parse is now
  a reason too: no parse pushes while the family reads leniently (*A lenient parse read as a reading*).
- **`TO_DATE` and `TO_TIMESTAMP` are not recognised, and the obstacle is a name rather than a
  format.** Each is *two* operators under one SQL name — Calcite registers `TO_DATE` beside
  `TO_DATE_PG`, implemented by `SqlFunctions.DateFormatFunction` and `DateFormatFunctionPg` — and
  which one a query resolves to depends on the libraries the connection enabled, which a `RexCall`'s
  name does not say. The first was measured and agrees with the `PARSE_` family on every spelling in
  the table; the second was not. Reference identity against `SqlLibraryOperators.TO_DATE` would tell
  them apart, and the operand order is the other way round (`TO_DATE(<text>, <format>)`), so it is a
  small entry rather than an empty one. Recognised, either would decline as every parse does now.
- **A microsecond or tick fraction has no parse spelling, and there is none to find.** Every fraction
  element the model has — `%E1S` through `%E5S`, `FF1` through `FF7`, `MS` — lowers to a Java
  *millisecond* field, which reads whatever digits are in front of it as milliseconds: `.678901` is
  11 minutes and 18 seconds rather than 679 milliseconds. Calcite's timestamps are milliseconds, so
  this is a property of the target type rather than a gap in the table. The shape Azure recommends is
  therefore one no format reads.
- **Neither has the separator-less basic shape**, for a second reason: the model's one-letter fields
  are greedy, so `%H%M%S` reads `030405` as hour 0 and minute 945, and .NET's `DateTime.TryParse`
  refuses `20240102T030405Z` outright, so the projection could not be read back either.

### Why the SDK writes an unsortable shape

Worth recording because it settles how common the mixed path is, and it is not a matter of opinion.
The .NET SDK never chose a date format: `CosmosJsonDotNetSerializer` is Newtonsoft at stock settings,
and Newtonsoft's ISO writer emits the *minimum* fraction digits because ISO 8601 treats trailing
fractional zeros as insignificant. System.Text.Json's ISO 8601-1:2019 profile trims the same way, so
switching serializers does not help. `DateTime.UtcNow` carries seven significant tick digits about
nine times in ten, so the shape wobbles between six and seven digits; a deliberately truncated value —
`DateTime.Today`, a parsed `"2024-01-15"` — drops the fraction entirely and sorts *after* everything
with one.

Azure's own documentation recommends `yyyy-MM-ddTHH:mm:ss.fffffffZ` and then asserts, wrongly, that
ordering "is preserved when they're transformed to strings". Two issues report the contradiction —
[#1468](https://github.com/Azure/azure-cosmos-dotnet-v3/issues/1468), closed with no fix or rationale
posted, and [#4904](https://github.com/Azure/azure-cosmos-dotnet-v3/issues/4904), open since November
2024 with no maintainer reply. `CosmosSerializationOptions` exposes no date handling and
`CosmosJsonDotNetSerializer` is `internal sealed`, so the documented format requires writing an entire
`CosmosSerializer`; requests to expose the settings ([#551](https://github.com/Azure/azure-cosmos-dotnet-v3/issues/551),
[#1813](https://github.com/Azure/azure-cosmos-dotnet-v3/issues/1813)) have stood for years.

So: a container written by an ordinary .NET application has a mixed path and is correctly refused, and
a container that applied a converter has one of the fixed shapes and is correctly licensed. That is
the distribution the gate is sized for.

### Clause-level

- **Native `IN` and `BETWEEN` — closed by measurement, not built.** `expandSearch` turns both into
  comparison chains, and the question was whether the native spelling is priced differently.
  Measured on a real account over five hundred documents: `IN` and its OR-chain cost *identically*
  at three, ten and fifty values — 6.06, 7.62 and 16.52 RU, matching to the hundredth — and
  `BETWEEN` costs exactly what its two comparisons do (7.90 RU). Neither form used an index on an
  unindexed path, so the reference's "index-friendly" is a property of the path rather than of the
  spelling. Emitting the native form would be a change with no effect.
- **`DISTINCT` with `ORDER BY` over a key only the filter proves present** — *small, and it waits on
  the statement node.* The null-placement rule refuses a nullable sort key, and a query that removes
  the nulls itself satisfies it: `WHERE t IS NOT NULL ORDER BY t` pushes over any document path, the
  sort reading what the filter beneath establishes (L1; `DESIGN.md` under *Ordering is a total order
  over JSON types*). Over a `DISTINCT` the placement is not the only gate: the key a `DISTINCT` binds
  is a question the sort's rule asks on its own walk and implementation asks again, so it reads the
  declaration (`CosmosAggregate.DistinctKeyBinding`), and a key only the filter proves present binds
  nothing and its sort stays in process — `CosmosDeclaredFactPlanningTests.ADistinctBindsItsKeyByTheDeclaration`.
  A statement node carrying the scope it was decided in (#148) would let the binding read the rows too.
  A key some documents lack is normalised, and whether `ORDER BY c.p` beside
  `SELECT DISTINCT VALUE { "p": IS_DEFINED(c.p) ? c.p : null }` orders the rows the way the projected
  key would is unmeasured (`DESIGN.md` under *Plan order is not clause order*).
- **A grouping or `DISTINCT` over a text accessor of an undeclared path** — *medium, and the shape
  is known.* It runs in process now: the service groups the stored values and SQL the rendering, so a
  stored `30` and `"30"` were two groups of what SQL calls one (review probes J1, J2 and J13;
  `DESIGN.md` under *An accessor keeps its guard wherever it is written*). A container declaring the
  path a string still pushes. A value has one rendering, so the groups by value refine the groups by
  rendering: push the grouping by the guarded value, read each key back as text, and finish by
  rendering in process, re-aggregating the partials the way `CosmosAggregateSplitRule` finishes a
  grouping set. That would recover every `GROUP BY` and `DISTINCT` over `JSON_VALUE` the decline
  costs, seven statements of the differential corpus when it was counted. The other way back, a key
  at the service that renders as the reader does — something like `IS_STRING(p) ? p : ToString(p)`
  under the guard — is only sound where the service's `ToString` spells every number and boolean as
  Java's `toString` does, which `1e30` (`1.0E30` in process) already suggests it does not; measure
  the spellings before writing that one.
- **A sort over a text accessor of an undeclared path** — *medium, and the shape is known.* It runs
  in process now, with its row limit: the service orders the stored value, by JSON type and numbers
  by value, and SQL the text, so over the typed container the label came back `'true'` before `'30'`
  and the price `'7'` before `'30'` (`DESIGN.md` under *Ordering a sort key the way it reads*). A
  container declaring the path a string still pushes. No single statement recovers the rest, since
  the service orders by a path and nothing else. Two would, in the shape section 5 gives the null
  placement: the strings, `WHERE IS_STRING(p) ORDER BY p` with the page, whose text is their value;
  and every other document, rendered and sorted in process, merged with the first by text. The page
  bounds the first statement and not the second, so it buys back a path that is nearly always a
  string and that nobody declared, and the cost model would have to know the second half's size.
- **A sort over a typed accessor of a path not declared its type** — *small, and the shape is
  known.* It runs in process now, with its row limit: `JSON_VALUE(… RETURNING INTEGER)` reads null
  for an object and an array, and the service sorts both after every number, so a page over the
  typed container's `label` came back `[null, null, 30]` where SQL answers three nulls
  (`DESIGN.md` under *Ordering a sort key the way it reads*). A container declaring the path the type
  still pushes. Easier than the text case, because every value of another type reads one null: the
  numbers, `WHERE IS_NUMBER(p) ORDER BY p` with the page, and the rest, whose key is null and needs no
  order, placed before or after them as the placement says. The cost model would have to know the
  second half's size, as there.
- **String orders the plan cannot prove: declared, or checked as the rows arrive; four shapes still
  declined** — *done, and small each for what is left.* Calcite compares strings by UTF-16 code unit, as
  Java does, and the service by code point, so the two part where a character above U+FFFF meets one
  between U+E000 and U+FFFF — private use, the CJK compatibility block, the fullwidth forms, U+FFFD.
  Measured on the emulator and on the probe account (`Service.StringOrderIsCodePoint`, and
  `Service.ConstantStringComparisonIsByCodeUnit` for two constants). Every order the service computes is
  asked of `CosmosServiceOrder` (`DESIGN.md`, *The service's order, asked once*). **A declaration proves it
  when the plan is made:** a JSON Schema `pattern` read as the characters a path may hold
  (`CosmosPatternReader`; *Reading a pattern as characters*), and an `enum`, a `const`, a stored form or a
  filter's `=` or `IN`, each of which the theory derives the characters from (*Characters, a fact of the
  theory*). **The rows prove the rest:** the anchored
  read (*The anchored read*) sends `ORDER BY c.id`, its page and its keyset seek `WHERE c.id > ?`, a sort
  over a declared string, a comparison against a parameter, `MAX(c.id)` and a `BIGINT` past int64, and the
  reader checks each value as it arrives and reads a fallback where one breaks the proof. Eight of the nine
  recorded divergences push again, held to the reader having done its work. What neither reaches:
  - **a comparison of two paths of unknown characters** — the rows the service drops never arrive to be
    checked. Only a declaration recovers it;
  - **a grouped `MIN` or `MAX`** — no one row to check. A grouped reread by key would, at a second statement
    per group whose extreme is no anchor;
  - **a comparison with a parameter under a `NOT`, or beneath a grouping, a `DISTINCT`, a rank or a lookup** —
    a weaker comparison under a `NOT` makes a stronger condition, and the recheck needs the rows the filter
    kept (`CosmosClauses.Recheck`); under `AND` and `OR` alone the conjunct is rechecked whole
    (`CosmosRecheck`). Since 3B the walk reads the rendering graph's admissions (`CosmosFilterStatement.Rechecks`),
    so a comparison proven exact, by a declaration or a sibling, no longer declines a grouping above it. Two
    recoveries, neither built: `NOT (x <= ?)` is `x > ?` in SQL's logic and the service's alike, so the
    filter could be read with each `NOT` of a comparison turned into the comparison it negates; and a
    `COUNT`, a `GROUP BY` or a `DISTINCT` over such a filter could carry its own statement as the primary
    and a row statement aggregated in process as the fallback, the value deciding which when the statement
    runs — two plans for one statement, which nothing here builds yet. Main pushed the aggregate with the
    exact comparison for every value, right only where the value is an anchor;
  - **a `REAL` key before the last**, for which no anchor is stated (within ±2^24 would do).

  The rest is not about characters: the null placement and the mixed-type keys, which **a sort split by
  JSON type** is for (section 5).
- **A grouped statement ordered by its key** — *small, and measured.* `GROUP BY k ORDER BY k` is
  accepted and honoured on Azure, both directions and with `OFFSET LIMIT`, but only where the select
  list carries an aggregate or the statement has a partition key: a grouped statement selecting only
  the key, sent across partitions, fails with SC2102, the SDK's cross-partition rewrite adding
  `c._rid`. `ORDER BY` an aggregate, or its alias, is refused. The groups are sorted in process now
  (chapter 9.4), which is correct and costs only the rows the groups are.
- **`ORDER BY` an array element** — *small, and measured.* `ORDER BY c.arr[0]` is accepted on Azure
  and answers as the emulator does; it is a path, so `CosmosServiceOrder` reads it as any other, a
  missing element undefined and first. Nothing binds an indexed element as a sort key yet.
- **`TOP` — closed by the same measurement.** Emitted for a rank clause and nowhere else. `TOP 10`
  and `OFFSET 0 LIMIT 10` cost the same 2.37 RU on a real account, so the spelling the adapter
  already emits is the cheaper of nothing.
- **A `JSON_VALUE` behaviour clause is dropped from a projection** — *small, and a wrong answer.*
  `SELECT JSON_VALUE(c."DOC", '$.flag' DEFAULT 'none' ON EMPTY)` renders as
  `(IS_PRIMITIVE(c.flag) ? c.flag : null)`, so a document with no `flag` reads null where Calcite
  answers `'none'` — found beside #181, and older than it. `IsJsonAccessor` admits a `JSON_VALUE` of
  any operand count and `TryJsonValueProjection` never reads the trailing ones, and the same leniency
  binds such a column to the bare path as text, which is why #181's boolean cast refuses a field. The
  sound answer is to address no path for a clause that substitutes a value; rendering `DEFAULT … ON
  EMPTY` as an `IS_DEFINED` ternary is the cheaper one, once Calcite's own answers are measured.
- **A string function pushes only where its characters are proved, and could push more** — *medium; what
  is left of a wrong answer closed.* `CHAR_LENGTH`, `SUBSTRING`, `LEFT`, `RIGHT`, `UPPER`, `LOWER`, the
  case-insensitive `LIKE` rewrites and the trims were pushed exactly over any declared string, and were wrong
  where a string held a character beyond U+FFFF, ß or the Kelvin sign, or white space at an end
  (`reports/verify-strings.md`). Each now pushes only where the facts prove the classes of character it needs
  absent, and is computed in process otherwise (since h10 the function rows, read by `Sql/CosmosFunctionSpellings.cs`;
  `DESIGN.md`, *What a string function computes, asked of its characters* and *A computed value is a place*). What is left:
  - **A weakening that would push them anyway** — *not built.* A filter could be sent as `(<pushed>) OR
    RegexMatch(c.s, "[\\x{10000}-\\x{10FFFF}]")` for a count, `"[^\\x00-\\x7F]"` for a case mapping, a test of
    the trimmed class at either end for a trim, with Calcite's filter kept above: the rows without the class are
    exact, and the rows with it are shipped and Calcite decides them. A projection would select a fallback
    member under a name no column has, keyed on the same test, and the reader would compute Calcite's value
    from it. **The warning:** a pattern `RegexMatch` cannot compile answers undefined, not an error, and an
    `OR` arm that is undefined drops the row it was there to keep — `RegexMatch(c.s, "(")` keeps nothing, and
    neither does its `NOT` (`reports/azure-axioms.md` 3.4). Each disjunct has to be one measured to compile on
    Azure and the emulator alike, as `[\x{10000}-\x{10FFFF}]` is. For `CHAR_LENGTH(s) = n` an index-friendly
    form exists, units lying between code points and twice them: `LENGTH(c.s) BETWEEN ceil(n/2) AND n`.
  - **`LIKE` over a declared string** — *done.* It was refused as a rendering whatever was declared, and the
    filter read whole documents where the same statement over an undeclared path pushed as a weakening. A path
    declared a string renders as the string, so it is pushed exactly as every other operator over one is: a
    prefix as `STARTSWITH`, another pattern as the service's `LIKE`, the containment shape only where the
    subject holds no U+0000, and a fold beneath one as the case-insensitive match where it is proved ASCII too
    (`CosmosDeclaredFactPlanningTests.ALikeOverAPathDeclaredAStringPushesExactly`).
  - **A declined function in a filter reads whole documents** — *a missed pushdown, small.* In a projection a
    function the service does not compute over a plain column now sends the column alone, `{"$f0": c.id}`
    (`CosmosProjectSplitRule.Narrows`), as it sends an accessor. In a filter, `WHERE UPPER(c."id") = 'AB'` over
    an `id` nothing proves ASCII is Calcite's, above a scan with no projection, and every document arrives whole
    though one property is read; beside a conjunct that pushes, the same, over fewer. Calcite's
    `PROJECT_FILTER_TRANSPOSE` would put the columns the filter and the projection read beneath the filter,
    where the split sends them; it is not in the rule set, and moving every residual filter's projection
    reshapes plans across the corpus, so it wants its own measurement.
  - **`_etag` declines what Azure's etags would push** — *decided, not a defect.* RFC 9110's grammar admits
    `obs-text`, 0x80 to 0xFF, read as U+0080 to U+00FF, so the theory gives `_etag` N and two of W (U+0085,
    U+00A0), and `UPPER`, `LOWER` and `TRIM` over it are computed in process, the property alone sent
    (`Metadata/CosmosServiceFacts.cs`). The etags Azure issues are a quoted GUID, ASCII; stating that would be a
    fact measured on Azure and not the grammar, which no axiom row pins. Measured and pinned, it would narrow
    the grammar to `"`, `!` and 0x23 to 0x7E.
  - **`REPEAT` and `REPLACE` read a length, and only a domain states one** — *small.* `REPEAT` pushes where its
    subject's length keeps the result within Azure's 10,000 code points, and `REPLACE` where its search holds
    something; a literal knows its own length, and a domain — an `enum`, a `const` — bounds a path's
    (`JsonValues.LengthsOf`). The schema reader does not read `minLength` or `maxLength`, which count code
    points: a `minLength` of n bounds the UTF-16 units from below by n and a `maxLength` of n from above by 2n,
    which is all the theory's units need of them (below, *The other bounds*).
  - **The emulator's U+0000, U+FDD0, `REPLICATE` and `REPLACE` are not Azure's** — *measured, the fix under
    way.* It stores U+0000 as U+FDD0 `0` and U+FDD0 as U+FDD0 `1` (`Facts/EmulatorStoredText.cs`), and counts,
    cuts, compares, orders and returns what it stores; its `REPLICATE` has no limit; and a U+0000 made from a path,
    by `CONCAT` or `REPLACE`'s replacement, fails the statement with a 500 (Appendix E). Measured on both images on
    2026-10-31, each an `Emulator` row: `Service.EmulatorComparesTheSpellingItIsSent` (a value sent in the stored
    spelling is exact for `=`, `IN`, `!=` and `STARTSWITH`, and for `ENDSWITH` and `CONTAINS` unless it begins
    with `0` or `1`; `CONTAINS(p, U+FDD0 '0')` is an exact test for U+0000), `Service.EmulatorCountsTheStringItStores`,
    `Service.EmulatorFailsANulMadeFromAPath`, `Service.EmulatorPointReadOfAnEscapedId` and
    `Service.EmulatorDecodesWhatItReturns`: a constant the service returns comes back decoded, so one sent in the
    stored spelling comes back as written, and a raw U+0000 returned anywhere is a 500. The writer now sends a compared
    value in the stored spelling — a literal, a parameter named stored for the binding to spell, a lookup key —
    queries an `id` or key holding either rather than reading or routing on it, and computes in process a constant or
    a parameter that may hold text anywhere else — a returned one, a `CASE` arm, a `COALESCE` operand, a function's
    operand, `MEMBER OF` and a generic `LIKE` pattern among them, sending a returned one spelled being cut ("Cut it",
    2026-11-01) — and refuses a list or object parameter holding either, a path or column named with either, and a
    `DELETE` or `UPDATE` reaching an `id` or key holding either, whose point write misaddresses there; the planted
    differential (`CosmosDifferentialTests.Planted.cs`, D1–D3, D14, the N and A rows, §4.6's R rows and
    `APlantedWriteStopsAtAnIdItCannotAddress`) holds each. The orders are refused: a text sort either way, `MIN` and
    `MAX`, and an ordering against a parameter, outright, or against a literal or another path over text that may
    hold U+0000, the order the emulator runs being E's, which puts U+0000 above every unit from U+0001 to U+FDCF; the
    planted differential's D4–D7 rows hold it both ways. A string function over a stored escape stays in process:
    under the emulator's set its rows and `CosmosFunctionSpellings.Refusals(call, set)` (h10) ask U+0000 and the high band U+FDD0 lies in of
    the operands its function works on — a count's, a reversal's, `POSITION`'s subject, each of `REPLACE`'s, every
    operand of a `CONCAT` and a `REPEAT`'s subject, a path among them, and a `LIKE`'s subject where its pattern holds
    `_`, `0` or `1` beyond a prefix, the fold's `ENDSWITH` and `CONTAINS` among them — and the planted differential's D8–D13 rows
    (`planted_text`) and the planted partition pass (`EveryPlantedPredicatePartitionsTheRows`) hold it. Azure's plans
    do not change. The differential corpus holds no U+0000 and no repetition near
    the limit, and the measurement tests that pin Azure's rows skip on the emulator's.
    **What Stage 3 owes it.** The readers' move takes none of it: the order family keeps the refusals in C#, and its
    one change there is a conversion's equality (*Order without equality licenses the last key only*, `DESIGN.md`).
    S carries the rest as data when it takes the parameterised `WHERE`: `Compare`'s refusal under the emulator (a path
    or computed text that may hold U+0000 against a parameter, a literal or another path), the compared positions sent
    in the stored spelling, and the string functions' emulator rules: since h10 the counts, `REVERSE` and `POSITION` are
    the axiom rows' functions and the class is deleted, while `REPLACE`'s, `CONCAT`'s, `REPEAT`'s and the `LIKE` patterns'
    stored rules, which no row measured, stay legality in `CosmosFunctionSpellings.Refusals`; `Compare`'s own code goes once S carries its rule. The predicate `NulOrdering` is measured
    again first: a raw `CONTAINS(p, '\u0000')` matches nearly everything on the emulator, and `CONTAINS(p, U+FDD0 '0')`
    is the exact test. The plant joins 3B's gate. Kill line 10's floors and TLP's `PushedPartitions` are per target,
    the emulator's this fix's (§10, *What the emulator's fix hands Stage 3*), and 3R lowers none of them.
  - **A bound parameter holding a lone surrogate** cannot be sent (`Service.LoneSurrogateParameterIsNeverSent`) —
    *named, and narrowed.* A literal is refused when the plan is made and computed in process; a column computed from
    parameters alone is computed above the statement and never sent; an anchored ordering is sent its bound alone, the
    value's slot left out, and the rows rechecked against the value bound; a conjunct holding such a value in any other
    comparison that `AND` and `OR` alone lead to, the keyset seek's equality among them, is sent as `true` in a
    statement written for it and rechecked whole by the reader, and so is a pushed weakening naming one, a string
    branch: the filter it is pushed in admits it as a conjunct of its own, which it cannot tell is a weakening, so the
    reader rechecks what Calcite's filter above checks again, where sending it as `true` alone would do
    (`CosmosSlotFallback`, `CosmosQuery.Fallback`, written by the printer since 3B's switch). A parameter any statement
    sent still names is refused by name (`CosmosQueries.Bind` and `Issued`, `Client/CosmosEncodable.cs`), where Calcite
    would have answered: a comparison the plan leaves beneath a `NOT`, in a `CASE` or beneath a truth test but
    `IS TRUE`, whose recheck is not two-valued; a statement beneath a grouping, a `DISTINCT`, a flat projection or a
    rank, whose rows the reader does not read; a lookup's probe, which binds each batch's statement itself; and a
    conjunct the translator keeps (`docs/23`'s conditions), whose slots carry no fallback entry.
  - **`POSITION` over a supplementary character differs on the emulator**, whose `INDEX_OF` counts code points;
    Azure's counts units as Calcite does, and the function is pushed (`Service.IndexOfCountsUnits`). The
    differential corpus asks it only over strings without one, and the `ORDER BY` yardstick names it as the
    family it meets (`Findings`).
  - **A function over a parameter, or over an array's element,** is computed in process: a parameter may hold
    anything until it is bound, and an element is no path a fact is about (below). Deciding a parameter's
    characters as its value arrives, as the anchored read does, would push the first.
  - **A function of a path compared with a parameter in a `WHERE` is measured past U+FFFF under `=` alone** — *small,
    the next probe-account run's.* Since 3B's switch S proves such a comparison on the function rows, which measure the
    value projected. In a `WHERE` on Azure `SUBSTRING` and `LEFT` compared by `=` with a value beyond U+FFFF answer as
    their projection, while `REVERSE(c.s) = @p` keeps nothing though its projection is true, and its `!=` drops that
    document as Calcite does, which cannot tell false from undefined (`reports/verify-strings.md` §4.4 and its
    appendix). So S reads `Service.ReverseComparedWithASupplementaryValueKeepsNothing` as every comparison of `REVERSE`
    with such a value answered anywhere, and computes each in process there but an anchored ordering, whose value holds
    none, and one in a conjunct the translator keeps, which it writes as before (*A conjunct the translator keeps still
    sends what the rendering graph declines elsewhere*). That row's pinning test,
    `CosmosStringFunctionMeasurementTests.AReverseComparedWithASupplementaryValueKeepsNothing`, has not run on the probe
    account in this form; it also asks `NOT (REVERSE(c.s) != @p)`, the ternary over `!=` and the four orderings, and
    against ASCII values above and below that document reversed the four orderings and `!=`, writing their answers for
    the row to narrow on. Until it runs, an ordering of `REVERSE` over a path that may hold such a character, which the
    anchored form sends on Azure with a value below U+D800, rests on the projection's measurement, as every function's
    comparison does. Not asked: `REVERSE` against a value from U+E000 to U+FFFF, any other function's comparisons but
    `=` against one past U+FFFF, and `REVERSE` of a path compared with another path that may hold one, which 3A sends.
    The next probe-account run asks them.
- **`LIKE`'s `_` — closed by measurement, not a defect.** It matches one code point at the service,
  and so does Calcite's: `a`, U+1F600, `b` matches `LIKE 'a_b'` in both, on Azure and on the emulator
  alike.
- **`\d` and `\w` are read as ECMA-262's** — *the owner's to confirm.* A validator in .NET's default
  dialect or Python's matches every Unicode digit or word character, U+FF10 and U+1D7CE among them, so a
  path declared `^\d+$` and validated that way can hold strings whose order the declaration claims and
  the service does not keep. JSON Schema names ECMA-262, and chapter 14.4 tells a user to spell the
  classes out. There is one reader of a pattern now, so refusing the two there would refuse them for the
  characters and the stored forms at once: consistent, and costing nothing a user cannot write as
  `[0-9]` — but every published date and integer pattern written with `\d` would lose its form.
- **A table's form is recognised from its language exactly** — *small, and the owner's decision.* A
  pattern admitting fewer strings than a temporal or numeric form — a month written `[01][0-9]`, an
  hour `[0-2][0-9]`, a fixed width with a first digit `[1-9]` — is no form, though every string it
  admits is the form's and both relations hold of them all. A UUID already reads its narrowings, its
  shape being decided (`DESIGN.md`, *One reader of a pattern*). Reading a table's narrowings is the
  same argument, read slot by slot against the definition's runs; the price is that a literal outside
  the narrowing, which the form can spell and no document holds, is compared rather than refused,
  which answers what the query does.
- **One language read as two** — *small.* The reader puts a pattern's strings in one structure by
  identities of the language (`CosmosPatternStrings`), and does not claim the converse: `^a$|^b$` and
  `^[ab]$`, or `^[0-4][0-9]$|^[5-9][0-9]$` and `^[0-9]{2}$`, are one language read as two, and a form
  written the first way is not recognised. Alternatives differing in one run of one character could be
  merged into one class; no published spelling of a form has been seen to need it.
- **Two values that may both be a JSON null are compared in process** — *small; closed as a wrong answer,
  left as a pushdown.* `=`, `<=` and `>=` between two paths that may each hold a JSON null kept the
  documents holding one at the service, which equates a null with a null where Calcite's comparison is
  unknown — over declared strings and declared integers alike, and for equality too (`CosmosServiceOrder.
  Compare` and `Equate`, measured on the emulator). They are declined now. A guard would push them: `NOT
  IS_NULL` on one side, in a positive position, which is what the filter's conjuncts are.
- **A computed value against a path that may hold another type is compared in process** — *small; closed as
  a wrong answer, left as a pushdown.* A value the service computes is read as its type's values, and, where
  its type admits a null, every other JSON type in its null class: a `CASE` writes a JSON null or hands a
  stored value through, and `CASE WHEN category = 'bikes' THEN NULL ELSE price END <= price` kept the
  marathon, whose price is null, on the emulator. So `price + 1 <= c.other` is declined too, though the
  service's arithmetic answers undefined over what it does not take and never a null. Saying which operators
  answer only undefined — measured for the string functions and division (`Service.StringFunctionsOverNonStrings`,
  `Service.DivisionIsFloatingPoint`), not yet for `+`, `-`, `*`, `%` or the numeric functions — would push them.
- **An array's element is no path the facts are about** — *medium.* `CosmosDocumentPaths.From` answers no
  document path for `$.tags[0]`, so a comparison over one is read as a path that may hold anything, and its
  rendering is weakened and rechecked however the array is declared. A declared `items` read into a fact of
  the element, in the theory, would let a declared array of strings compare its elements at the service.

---

## 5. Planner

### Nullable aggregates — *the guard stands in for the type*

The null-semantics refusals are the biggest source of declined aggregates: `SUM(c.v)` over a nullable
column is `undefined` at the service where SQL skips the null. The fix is rewriting the rendered
argument so Cosmos skips it too — aggregates skip *undefined*, and arithmetic on a JSON null yields
it, so `SUM(c.v * 1)` is the candidate for a column known to be numeric. The rewrite is type-directed
and cannot be applied blindly (`* 1` over a string silently drops it from `MIN`/`MAX`), and a
document path has no declared type — but the service answers the type question itself, so
`IIF(IS_NUMBER(c.v), c.v * 1, undefined)` guards the rewrite per row where a declaration would have
guarded it per column. Section 6 rejected the declaration; this is what stands in its place.
Measure on the emulator before building: that the null is skipped, that an all-null group comes back
as SQL's null does, and that `* 1` does not disturb a large integer.

### A sort whose null placement disagrees is declined, and need not be — *medium*

Today the service's null placement is a constraint on the caller: `defaultNullCollation` must say
`LOW` or every sort over a nullable path silently declines, which the manual carries as an
integration requirement. That is the adapter asking the query to match the store rather than
implementing what Calcite asked for.

It can be implemented, because **the store is a toolbox rather than a counterpart**. Nulls all
compare equal, so their order among themselves is free, and the requested placement is a
concatenation:

- the non-null rows, ordered, from one statement;
- the null and absent rows, in any order, from a second — `WHERE NOT IS_DEFINED(x) OR IS_NULL(x)`;
- read in whichever order the collation asked for.

That is exact rather than approximate, and it is the same partition-and-merge shape as the guarded
temporal sort in section 4. What it costs is a second round trip, an `OFFSET`/`LIMIT` that has to be
split across the two halves rather than pushed to either, and a null half that is unbounded in
principle.

**What is not available is doing it in one statement.** Ordering by a computed key that puts the
nulls where they are wanted needs an expression in the clause, and the service refuses those —
`ORDER BY IIF(…)` answers 400, error 2206, measured. A second sort key is refused beside a distance
for the same reason. So the two-statement shape is not one option among several; it is the option.

**A distance makes this more pressing than it was.** A computed distance is always nullable, where a
promoted `id` is not, so a distance-ordered query needs `LOW` in every case rather than only when the
path happens to be nullable — see the geography items in section 4, and
`CosmosSortRuleTests`, which sets it for that reason.

### Pushing part of an expression — *done*

`CosmosProjectSplitRule` partitioned a projection by whole expressions and never looked inside one, so
`CAST(JSON_VALUE(DOC, '$.n' RETURNING VARCHAR) AS DOUBLE)` was residual whole and what it needed was
`DOC` — a document across the wire for one scalar the service was willing to extract. It now walks the
residual for the maximal sub-expressions that translate, projects each as a column, and rewrites the
residual to read them. `DESIGN.md` records it under *Splitting inside an expression, not only between
them*.

The two things the entry said to get right were the ones that mattered. **Maximality** is the walk
being top-down with the first success taken whole, so a split cannot push a path and then compute an
accessor above it. And **what the residual still reads** is collected by that same walk rather than
from the original expression, which is what saves the bytes: an input reached inside a fragment is
supplied by the fragment, and sweeping the original would have projected `DOC` beside the scalar taken
out of it.

The reading worry turned out to be the opposite of a trap. A fragment is a column, so it is read by the
column's own rules — and that is precisely what makes a rendering reading *safe*: a plain `JSON_QUERY`
cannot be rendered in place inside an expression, because its value is text the reading produces and
the service cannot, but lifted out into a column there is a reading to produce it. The split supplies
what the refusal said was missing rather than working around it.

**The correctness half of #125 is closed too, and this entry said otherwise until it was measured.**
It read: a residual that *consumes* an array still evaluates in process, where Calcite cannot produce
one. That was written while the adapter pushed `JSON_VALUE(… RETURNING … ARRAY)`, whose in-process
answer is null — so lifting a projection emptied the column. Two things since have removed it.
`JSON_QUERY`'s array `RETURNING` does produce an array in process, so a residual over one reads a real
list; and `JSON_VALUE`'s is now refused in every clause, so the case the sentence was about is not
pushed at all and its null is the engine's own answer rather than a divergence. Measured:

```
CARDINALITY(JSON_QUERY(DOC, '$.tags' RETURNING VARCHAR ARRAY))  ->  pushes whole, ARRAY_LENGTH(...)
(JSON_QUERY(DOC, '$.tags' RETURNING VARCHAR ARRAY))[1]          ->  array pushed as a column, ITEM above
CARDINALITY(JSON_VALUE(DOC, '$.tags' RETURNING VARCHAR ARRAY))  ->  nothing pushed, null in process
```

`AResidualConsumingAnArrayReadsThePushedColumn` holds the middle one.

**What it still does not do**: a fragment is only ever as good as the translator — an operator with no
Cosmos form over operands that also have none pushes nothing, as before.

An earlier version of this entry said executing a residual could not be verified offline, the
enumerable adapter's `ClrEnumerableProject` being unimplementable. **It is verifiable, and the claim
was a missing pass read as a defect.** `ClrCursorProject.Implement` throws exactly as Calcite's
own `EnumerableProject.implement` does, and the rule that rewrites one into a calc is a
`TransformationRule` — `VolcanoPlanner.addRule` will not register one against a `PhysicalNode`, so it
can only fire in a hep pass run over the chosen plan, which is what `Programs.standard`'s last pass is
for. The harness now runs it, and `ShouldComputeAResidualCastOverThePushedFragment` reads the row
back. Filed and closed as not-a-defect:
[calcite-dotnet#155](https://github.com/ikvmnet/calcite-dotnet/issues/155).

One thing fell out that was not asked for: because the pushed half is now a `CosmosProject` binding a
path, a sort above it has something to name. The temporal cast this file recorded as blocked before the
sort now pushes where the container declares the shape — and `DESIGN.md`'s account of when
`SORT_PROJECT_TRANSPOSE` declines a cast key was corrected with it, a declaration being a licence the
old wording did not allow for.

### Smaller rules

- **Binding the traversal element in `TryBindOutput`** — *small, and blocked on one measurement.*
  `CosmosUnnest.Implement` binds the element to its traversal alias; `TryBindOutput` leaves it
  unbound, so a rule deciding above a correlate sees a column with no path. A predicate no longer
  needs this — `CosmosFilterCorrelateRule` and `CosmosUnnestRule` between them push one that is written above
  the traversal — but a *projection* over the element still declines and would not have to. What
  stops the one-line change is that the same binding would let `CosmosAggregateRule` group by the
  element, and whether Azure accepts `GROUP BY t0` over `JOIN t0 IN c.tags` is unmeasured. `ORDER BY
  t0` is a 400 there and accepted by the emulator, so this is precisely the shape where the emulator
  cannot answer. Measure it against an account before binding it. The change is now one place for
  both forms a traversal takes — `TryBindTraversal`, which the logical `Correlate` and the converted
  `CosmosUnnest` share since the lookup join's implementation-time walk found no case for the second.
  A lookup whose container side projects the element is the other consumer it would unblock.
- **Tuple indexes** — *small, and unclaimed.* The one indexing-policy declaration
  `CosmosContainerMetadataReader` still does not read. Nothing consults it yet, which is why it was
  left where the full text and vector paths were not.
- **The full text and vector gate reads the policy and the index as one list** — *small, and it is a
  measurement rather than work.* `IsPathFullTextSearchable` and `IsPathVectorSearchable` ask whether
  the container declared **anything** about a path, because the reference and the measurement here
  disagree about which of the two declarations is required — the reference now calls both indexes
  something a query benefits from, and the 400 measured here was over a path with neither. The union
  is the weakest gate both readings agree on. What would tighten it is measuring, against a real
  account, a full text predicate over a path named in the container's full text policy but *not*
  indexed: if that is a 400 too, the two lists want reading separately and the gate wants both.
  See `DESIGN.md` under *The declaration decides whether a full text or vector function pushes*.
- **Computed properties** — *medium.* A container can declare named, queryable, indexable computed
  paths. Their names are read now, for one question only: a sort over one pushes only where an
  included path names it, which Azure requires. Declared metadata is the one kind this adapter trusts, so they should promote to real columns
  with real index awareness rather than being reached as ordinary document paths.
- **The projection split sends a column it pushes whole again as another column's fragment** — *small, the
  wire alone; on `main`.* `CosmosProjectSplitRule` keys a fragment apart from the columns it pushes whole, so
  `SELECT c."id", JSON_VALUE(c."DOC", '$.b' RETURNING BOOLEAN), JSON_VALUE(c."DOC", '$.b' RETURNING BOOLEAN)
  IS NOT TRUE FROM ordering AS c` sends `(IS_BOOL(c.b) ? c.b : null)` twice, with a filter kept in process or
  without. The answer is Calcite's. `CosmosProjectResidualRule` takes the whole column for a fragment equal to
  it, and the split would do the same.
- **Over a view computing a column, the weakening derived over the view is sent beside the stronger one
  derived beneath it** — *small, the request alone; since #272.* `CosmosFilterSplitRule` weakens a filter over
  a projection as it weakens any other, and sends that weakening beside the one the transpose derives beneath
  the view, so `SELECT t."id" FROM (SELECT c."id", c."DOC", LOWER(JSON_VALUE(c."DOC", '$.s')) AS "ls" FROM
  products AS c) AS t WHERE CASE WHEN t."ls" = 'q' THEN JSON_VALUE(t."DOC", '$.k') = 'a' ELSE
  INITCAP(JSON_VALUE(t."DOC", '$.name')) = 'Steel' END` sends `WHERE (((c.k = @p0) OR IS_DEFINED(c.name)) AND
  (IS_DEFINED(c.name) OR ((c.k = @p1) AND IS_DEFINED(c.s))))` under both targets, where before #272 it sent
  the second conjunct alone, which implies the first. No answer changes; the service evaluates a test its
  sibling implies. The proper fix is the facts graph's: relating the two weakenings, so that one is found
  applied beneath the other or deleted beside it, a change of its own.

### A row's width is weighed at the wire and nowhere else — *medium*

`CosmosToClrCursorConverter` is the wire, and since #125 it costs rows times the width it
carries rather than rows alone — which is what lets a partial projection win, a pushed projection
having no measurable benefit before it.

**Width used to be a column count, and #145 was the day that broke.** The entry here predicted the
shape of it: a count answers badly the moment two plans differ in *which* columns rather than how
many. Field trimming makes that the ordinary case rather than an exotic one — Calcite's trimmer runs
in every host and leaves a `LogicalProject(DOC)` above the scan, so the subtree being converted is
already one column wide and pushing the query's real projection *widens* it. Counted, that charged
back exactly what the projection saved; the two plans then tied on rows, which is the only component
`VolcanoCost` compares — it does not consult `cpu` or `io` at all — and the tie went to whichever was
registered first. One column passed and two failed, which is what made a cost problem look like
anything but one. The converter weighs the document now: by `CosmosContainerStatistics` where a size
was measured, and by a floor of six values where none was, six being the system properties the
service returns with every item and therefore needing no measurement.

**What is still owed is the metadata provider, not another patch to the converter.**
`getAverageRowSize` is the metadata for this and it does not answer: measured over these plans it
returns `null` at every node — scan, projection and converter alike — so nothing was scaled by it and
the count was doing all the work. A `RelMdSize` handler registered for the Cosmos nodes would answer
`averageRowSize` and `averageColumnSizes` from what the adapter knows and Calcite cannot infer, and
would feed every *other* cost decision that still sees rows and nothing else. The converter knowing
its own width leaves those untouched: nothing below it prices what it returns, so a projection pushed
under a sort or an aggregate is still free as far as the model can see, and `io` is still `0.0` at
every node of every plan.

**And what a value weighs is a guess.** The document is weighed in values, so something has to say
what one value is worth; 64 bytes is chosen to over-state a value and therefore under-state the
document, which is the direction that can only ever under-sell projecting and never over-sell it. A
measured figure would come from the same place the handler above would.

### A merged hierarchy still takes seconds to plan — *medium, and half of it is the host's*

Since #201 the self-join merge fires before anything else and prunes the joins it replaces, which took a
five-view hierarchy from 8,250 registered expressions to about 1,200 and from minutes to seconds. A query
over one view registers about 135 and plans in a few hundred milliseconds, and that is the bar. What is
left, measured offline through the host's prepare (`CosmosPlanningTests`):

- **Constant reduction compiles every time.** `ReduceExpressionsRule` hands the constants it folds to the
  planner's executor, the host's `RexExecutorImpl`, which compiles them through Janino — about a quarter of
  a second each under IKVM — and nothing caches the result. The discriminator's comparison is folded once
  per filter spelling that carries it, fourteen times for one expression. A cache keyed on the expressions,
  in the host's prepare, took the first query from 7.5 s to 5.8 s. It is the host's to make; nothing here
  can, short of a rule that folds literal comparisons first.
- **Calcite still explores the projections and filters above the one read.** The query's filter is pushed
  through the merged projection a step at a time, each step a new spelling of the condition and a new set,
  and every projection is registered again over each. A substitution rule that read the whole stack as
  one projection over one filter was tried and made it worse: `RexSimplify` will not flatten the nested
  boolean `CASE`s that pushing the discriminator comparison into the merged `CASE`s leaves, so the read it
  built did not render whole, it could not prune, and it only added alternatives. It would need a
  simplification of `CASE` with boolean arms that Calcite does not do — and pruning that is safe only where
  what replaces the stack pushes whole.
- **The translator runs in rule matching.** `CosmosFilterSplitRule` and `CosmosProjectSplitRule` translate
  every candidate to decide it, about a sixth of what remains.

### Recorded decisions worth revisiting

- **`SELECT VALUE` for a single column** — `DESIGN.md` chose the uniform object form deliberately,
  "whatever the arity", and the materializer depends on it. A single-column projection could be bare
  scalars. Reversing a recorded decision is the work; the code is trivial.
- **`SELECT *` sends promoted columns twice** — `DOC` is the whole document and every promoted column
  is a path within it. Reading them out of the document client-side would avoid it; the saving is a
  few short scalars against a whole document, so smaller than it first looks.

---

## 6. A container's declared facts

Built, #93: a JSON Schema on the `containers` operand, read into `(path, claim)` atoms the planner
asks, and reasoned about since on Eggnog (*The fact reasoning on Eggnog*, below). `DESIGN.md` under *What a caller may declare beyond it* is
the design record — the model, the measurements, the keyword audit and the trust boundary. What is
below is what it does not do yet.

**This does not reopen the typed column**, which section 7 records as rejected and which stays
rejected. Nothing here gives a path a SQL type or promotes it to a column; the row model is
untouched. A fact says how a value is *stored*, which is a narrower thing than a type and is the
thing `TODO.md` already asked an operand to carry under *Rewriting a typed comparison into one the
service can evaluate*.

### Consumers for `PreservesOrder` — *partly built in #106; what is left is below*

Two bits are set per representation and, until #106, only one was read. `PreservesOrder` says the
lexical order of the stored strings is the order Calcite compares in.

The full account of what #106 built, measured and deliberately left — including the wrong answer it
turned out to be fixing rather than a feature it was adding — is under *Rewriting a typed comparison
into one the service can evaluate* in section 4, which is where the argument lives. In this section's
terms:

- **Range comparisons** against a temporal literal, lowered to string comparisons with the literal
  rendered into the declared stored shape — **built**. `=`, `<>`, `<`, `<=`, `>` and `>=` over
  `CAST(<path> AS TIMESTAMP)` and over `JSON_VALUE(…, RETURNING TIMESTAMP)`. A literal finer than the
  stored shape is refused rather than truncated, truncation not being an equivalence.
- **`ORDER BY` with a `FETCH`** — the difference between reading a page and reading the container,
  which is the largest number in this whole area. **Half built, and the half that was missing was
  not the half this entry expected.** `JSON_VALUE(…, RETURNING TIMESTAMP)` already resolved to a path,
  so a sort over one was already pushing — *ungated*, as a lexical string sort the plan believed was
  chronological, which is a wrong answer over any path whose shape is not fixed.
  `CosmosSort.OrderIsLexical` now gates it. This entry's original case — a sort key that is a *chain*
  rather than a path, where the rewrite is to drop the order-preserving chain and leave the raw path
  — was built for the `PARSE_` family and not for the rest: `PARSE_DATE(<format>, <path>)` and its
  siblings bind the ordinal through `CosmosProject.OrderingCandidateOf`, gated on the format reading
  the declared shape as well as on the two bits, and since the parse was measured to read leniently
  that gate refuses every format (section 4). The plain `CAST` and the `REPLACE`/`SUBSTRING`/`CAST`
  a view writes are still outstanding, and for the reason section 4 gives rather than for want of the
  mechanism — what the cast's column would *read back as* is its own question. See *Ordering by a
  rendered column* below, which is the same mechanism at a different site.
- **`MIN` and `MAX`**, which are the same argument over an aggregate — **not built**. The site is
  `CosmosAggregate` rather than the sort or the rewriter, and the condition is the statement-wide one
  for the same reason a sort's is: nothing rechecks an aggregate either.

### Ordering by a rendered column — *built; the temporal spelling is not, and the reason is recorded*

Projecting `CAST(<path> AS UUID)` renders as of #100, so a sort on a *neighbouring* column pushes.
The column itself binds to no path, a cast resolving to none, so `ORDER BY` on it was refused —
correctly, the guarded accessor not being the value and a stored order being the compared order only
where the form says so. Binding it meant recording that an ordinal addresses a path *for ordering
only*, gated on `PreservesOrder`: the same two-bit question as the entry above, asked at a different
site.

**Built.** `CosmosImplementor.Orderings` carries, per ordinal, the candidate a sort may order by
where the ordinal binds to none — recorded by `CosmosProject.Implement` as the binding walk derives
it — and the sort licenses it (`CosmosSort.OrderingPaths`, through `CosmosProject.IsOrderable`), at
the rule and again at implementation, of the facts the sort was decided under: what the filters
beneath it establish (L1), so the rule and the implementation cannot drift apart, and a form only a
kind declares licenses the order beneath a filter keeping that kind. Measured, with a `FETCH`:

```
SELECT VALUE { "id": (IS_PRIMITIVE(c.ref) ? c.ref : null) } FROM items c ORDER BY c.ref ASC OFFSET 0 LIMIT 5
```

— a page read at the service, against a whole container read in process before.

**And #142 is what made the first condition reachable for an ordinary container.** The form had to
preserve order, and only a `pattern` confining the first hex digit gave that — which in practice
meant v7 and nothing else, so every v4 identifier and every unconfined declaration was refused and
the sort ran in process with the projection collapsing to whole documents beside it. That was the
signed comparison, and [CALCITE-7716](https://issues.apache.org/jira/browse/CALCITE-7716) removed it
in 1.43; `CosmosStoredForms` now reads `calcite.uuid.unsigned.comparison` and the unconfined rows
carry `PreservesOrder` from it. Measured in the report: ordering a 9,370-row view by its key did not
return in 120 seconds in process. Nothing in this entry's machinery changed — the condition it asks
is simply now met.

**Two conditions, and the second was not in this entry's original statement.** The form has to
preserve order, which is the two-bit question above. And the guard the projection renders has to be
*vacuous*: the column comes back as `IS_PRIMITIVE(c.ref) ? c.ref : null`, so over a document holding
an object at the path the column is null while the path is the object — and Cosmos sorts an object
above every scalar while null sorts below them. A path declared present and a scalar admits no such
document, which is the same claim the null-placement rule already makes of any sort key;
`CosmosServiceOrder`'s null class (R3) is now where both ask it.

**The temporal spelling is _not_ closed by this, and the obvious reading that it is was wrong.**
`ORDER BY CAST(<path> AS TIMESTAMP)` looks like the UUID case with a different type, and the sort
machinery would carry it — `OrderingPathOf` admits a temporal cast and the form licenses the order.
The obstacle is a step earlier: the projection does not push, so there is no `CosmosProject` to
record the binding on. Measured:

```
ClrCursorSort(sort0=[$0], dir0=[ASC])
  ClrCursorProject(at=[CAST(JSON_VALUE($0, '$.at')):TIMESTAMP(0)])
    CosmosToClrCursorConverter
      CosmosTableScan
```

#100 made the `UUID` cast renderable as a guarded accessor; nothing has done that for a temporal one,
and section 6 records why it is not the same job — `CAST(<string> AS TIMESTAMP)` accepts only
`yyyy-MM-dd HH:mm:ss` and raises on every ISO-8601 form a document stores, so what such a column reads
back as is its own question.

### The value claims are read as conclusions now, and only the first of three

`EqualTo`, `OneOf` and `NotEqualTo` were produced from `const`, `enum` and a discriminated `oneOf`,
carried through `Entails`, and used as **premises** — what a query proves, to unlock a guarded fact.
Nothing read one as a **conclusion**, as a statement about the data that changes a plan. The same
shape `PreservesOrder` was in before #106, and not recorded here either until now.

**Built: a contradicted predicate keeps nothing.** `JsonFact.Excludes` is the exclusion table beside
`Entails` — a separate table because exclusion is not entailment's negation, most pairs being neither,
and `JsonFactSet.IsContradictory` asks it of every path. Where the container's declaration and the
query's own conjuncts cannot both hold, `CosmosFactRewriter` answers the constant. Declare
`status` as `enum: ["active","archived"]`, ask for `'deleted'`, and the plan carried
`CosmosFilter(condition=[false])` rather than a comparison, until the request was decided at the request
(below). A guarded declaration reaches the same
answer by the argument it always uses: over a document the guard does not cover the conjunct that
proved it has already excluded the row. Since 2026-11-10 only where nothing in the `WHERE` can fail on a
document the declaration admits, a request left unsent standing in for the service's answer (`DESIGN.md`, *The
reduce asks every row false*).

**Built since: it costs no round trip.** The constant was reached inside the converter, so it landed
on a `CosmosFilter`, and `CoreRules.FILTER_REDUCE_EXPRESSIONS`, configured for a `LogicalFilter`, never
saw it. Since 2026-11-15 the plan holds the condition as the query wrote it, lowered, and the statement is
asked once, when the plan is implemented, whether its `WHERE` keeps nothing and raises nowhere; where it does,
no request is made in any host (`CosmosQuery.SendsNothing`; `AContradictedPredicateIsReducedToTheConstant`). The
paragraph below is what it sent before: a converted filter carrying the constant.

**And one thing is measured only on CI.** The constant renders as `WHERE @p0` with a boolean
parameter, because the translator binds every literal rather than inlining — deliberately, so that
statement text is independent of data. Whether Cosmos accepts a lone bound boolean as a whole `WHERE`
clause is a question about the service, and no service-backed class declared a schema on a container
it could query, so nothing reached the path. `CosmosConnectionFunctionTests` now builds a second
container, `catalog`, declared with an `enum`, and asks it for a value outside the domain; a sibling
test asks for one inside it, so an empty answer is the contradiction rather than an empty container.
Both need a service and report inconclusive without one, which means the `linux-x64` leg is where they
actually run. The failure mode being guarded against is narrow but real: the rewrite turns a query
that was merely slow into one that does not run.

**Also built: a declared tautology is not asked.** Where the declaration and the other conjuncts make
a conjunct true of every document, it decides nothing, and `CosmosFactRewriter` deletes it — asked of
the predicate oracle under the deletion's licence, every sibling and never the conjunct itself, one at
a time. It was an equality whose path the declaration made present and that value; it is any shape the
oracle decides: an `IN` covering a required enum, a `<>` outside one, `IS NOT NULL` of a required
scalar, a range a `CAST(… AS DOUBLE)` reads inside the declared bounds, a disjunction holding a sibling
for a branch. `required` is still the whole of the argument: a declared value says what a path holds *if
it holds anything*, and a document with no `kind` keeps no row of `kind = 'A'`. Where every conjunct
goes, the statement is sent with no `WHERE`; the plan deletes none of the filter, since 2026-11-15.

**The payoff this was predicted to have, it does not have, and that is worth recording.** This entry
said it would unblock a point read, on the reasoning that `TryExtractPointRead` refuses any conjunct
that is not an `id` or partition-key equality — so a redundant conjunct stood between a routed query
at 2.82 RU and a point read at 1.00. Measured, the read is reached either way: `CosmosPointReadSplitRule`
already partitions the conjunction and holds the extra conjunct back, which is what #92 built it for.

What changes is that the conjunct held back was then **rechecked in process for every row the read
returned**, and a conjunct no document can fail has nothing to recheck. Measured, over the same query
with and without the declaration:

```
declared:  CosmosToClrCursorConverter … (the conjunct is gone)
plain:     ClrCursorFilter(condition=[=(JSON_VALUE($0, '$.kind'), 'A')])
             CosmosToClrCursorConverter …
```

A plan node and a per-row test rather than a request. Smaller than this entry claimed, and still worth
taking — and the statement sent is one predicate shorter either way.

**Also built: a declared partition key routes.** `CosmosPartitionKeyExtractor` reads the key off
what the container declares as well as what the predicate pins — so a query pinning only an `id`
supplies the key and reaches a **point read**, which is the saving the tautology entry above was
predicted to have and does not. Measured, over the same query:

```
const + required:  pointRead=[x]  pk=[<value>]  complete=True
const alone:       pointRead=<null>  pk=<null>
nothing declared:  pointRead=<null>  pk=<null>
```

About 1 RU against 2.3 at best for the query, before the fan-out the query would also have paid.

**The presence claim matters more here than anywhere else it is asked.** A partition key *routes and
does not filter*, so supplying a value some document does not hold does not return fewer rows — it
returns rows from the wrong partitions, which is to say none of the right ones. A `const` without
`required` still admits a document with no such property, which Cosmos places in its own partition,
and routing past it would lose it.

**Now the oracle's, and a guarded fact routes too.** The pin is `Present` and one value in the facts
of every conjunct and the declaration (`OracleLicence.Kept`): the statement routed still applies its
whole predicate, so a partition it skips holds no row the predicate keeps, and a key a sibling's kind
declares is as safe to route on as one the predicate names — `kind <> 'b' AND kind <> 'c'` over a
required enum routes to `a`. A point read, a batch of them and a whole-partition delete apply no
predicate and read only the conjuncts that pin their keys, with every other conjunct `Always` there
(*The predicate oracle*, below; `DESIGN.md` under *The oracle in the planner*). A declaration
disagreeing with the predicate describes a document the predicate excludes, which the oracle reads as
a scope that keeps nothing and pins nothing, and the statement is not sent where nothing in the `WHERE` can
fail (since 2026-11-10). Where something can, routing still pins nothing,
and the statement fans out.

**Which leaves the fan-out measurement below as the thing this is priced on, still untaken.** All
three conclusions a declared value supports are now read; what none of them has is a number from a
container with more than one physical partition.

### A declared type makes a parameterised comparison exact — *built, and it took the sibling with it*

`WHERE <path> = ?` was weakened to a definedness test even where the container declared the path a
string. The weakening exists because the accessor renders every JSON scalar as text, so an equality
against text is exact only where the text is one no number and no boolean renders as — a fact about
the *value*, and a parameter has none. A declared `type: string` settles it from the other side: if
the path holds a string and nothing else, the rendering *is* the stored value and the comparand need
not be inspected at all. The equality branch of `WriteComparand` now makes the move the ordering
branch beside it has made since #93.

**The sibling in the entry below went with it.** A literal `= '30'` against an undeclared path pushes
as `(c.t = '30') OR (c.t = 30)`, the alternative covering a stored number the accessor renders as
`'30'`. Where the container says the path holds a string there is no such document, and the same
check deletes the alternative.

**The first attempt was unsound**: the facts a comparison was rendered from held what it established
itself, and `= '30'` certified itself exact (#117). The strata make that unrepresentable; `DESIGN.md`
under *Which facts may justify what*.

**A declared instant took the parameter too (#182).** A comparison of a stored instant against `?` is
written in the path's own spelling when the statement runs, the slot carrying the form and the way a
value between two spellings rounds — `DESIGN.md` under *A prepared statement's value belongs to the
execution*. The instant #182 reported reads through a parse, which reads leniently and is computed in
process again; what keeps the move is a calendar date's cast, where the translator writes the comparison
(below), with its day zero (*The date cast's day zero*, section 4). A declared UUID took it next
(#207), the slot carrying the UUID form and the value spelled into it when it arrives. The numeric
forms still lower against a literal only: the same move would take them, with an integer written into
its width, and nothing has asked.

**Since 3B it is the rendering graph's proof.** A comparison with a parameter is a pair of the path's place and the
parameter's, so a declared string makes a text comparison exact by the graph's gate rather than by `WriteComparand`'s
check. The instant and the `UUID` are written in the stored spelling only where the translator writes the comparison: a
stored date's `SAFE_CAST` or `TRY_CAST`, a `UUID` cast through `RenderingFamily.Owns`' arm, a conjunct it keeps, a
projected condition. A calendar date read through a plain cast and compared with a parameter where the conjunct is the
graph's is computed in process (*A calendar date read through a cast and compared with a parameter is computed in
process*).

### A null parameter is not SQL's null at the service — *done; its cost on Azure is owed*

A parameter is bound as it arrives, and a SQL `NULL` arrives as a JSON `null`, which the service compares
as a value. Measured against the emulator, over one path holding `true`, `false`, `null`, a string, a
number and nothing:

| | keeps | SQL keeps |
| --- | --- | --- |
| `c.flag = @n` | the document storing `null` | nothing |
| `c.flag != @n`, `NOT (c.flag = @n)` | every document holding something other than `null` | nothing |
| `c.flag > @n` | nothing | nothing |
| `c.t <= @n`, `c.t >= @n`, `c.t BETWEEN @n AND @m` | the document storing `null` | nothing |
| `c.t IN (@n, 'apple')` | `apple` and the document storing `null` | `apple` |
| `c.t NOT IN (@n, 'apple')` | every document holding something other than `null` or `apple` | nothing |

So every parameterised equality, inequality and negated equality answered rows a null parameter should
not, and so did `<=`, `>=` and `BETWEEN` over a path that may hold a JSON null, `IN` and `NOT IN` with a
parameter among the values, and an `OR` beside any of them: measured again over the differential's
`ordering`, whose `t` is declared a string or null, `t <= ?` and `t BETWEEN ? AND ?` bound to nulls kept the
document storing a null, `t NOT IN (?, 'apple')` every other, and `t = ? OR s = 'a'` the null one beside
`a`. The guards `WriteComparison` wrote were about a null at the *path*.

**Done: the parameter is guarded too**, in every position its operator would keep a row for a JSON null —
`NOT IS_NULL(@p) AND` before `=`, `!=`, `<=` and `>=` in a positive position, `OR IS_NULL(@p)` after `=`,
`!=`, `<` and `>` under a `NOT` (`DESIGN.md`, *A prepared statement's value belongs to the execution*). The
differential's parameter rows bind each shape to a null and to a value. **Still owed:** what the test costs
on Azure, where it is a constant the service may or may not fold before it picks an index; not measured. A
host that rewrites `= NULL` into `IS NULL` before it sends anything, as Entity Framework does, never sends
one, which is likely why nothing had reported it. Since 3B the test is the rendering graph's choice among the
forms its templates propose, kept where SQL's null needs it and dropped over a path that holds no JSON null;
the cost is still owed for every form that keeps it.

### A parameter Calcite cannot convert fails where no row reaches it, and answers beside a request decided unsent — *small, a bridge, and the fix is not planned*

The bind converts each parameter's value to its type with Calcite's own conversion (`CosmosQueries.Bind`,
`Calcite.AParameterIsConvertedToItsTypeWhenRead`), and a value that conversion refuses — a string that spells no number
bound to a numeric parameter, a NaN or an infinity bound to a numeric one, anything but a value of its type bound to a
`BOOLEAN`, a `UUID`, a date or a timestamp — fails the statement by name before it is sent, whether its text names the
parameter or leaves it out (`CosmosQuery.Unsent`). Calcite fails only once a row reaches the parameter's reading, so
these cases part from it:

- **where no row reaches the parameter's reading and the request reads it, or leaves out what reads it**, the adapter
  fails where Calcite answers: over a container holding no row, where the `WHERE` keeps none, or where a page begins
  past the last row, for a parameter in the select list, Calcite answers no rows; where rows reach the statement but
  none the `CASE` condition or arm that reads the parameter, Calcite answers what the rest of the `CASE` decides,
  through its own driver with any value it cannot convert and through the ADO.NET driver with a NaN bound to a `DOUBLE`
  parameter (`Calcite.AParameterIsConvertedToItsTypeWhenRead`, of an arm); and where Calcite's simplifier takes the
  reading out of what it evaluates and the adapter's plan keeps it, in the text, as in `(n = ? OR t = 'x') AND t = 'x'`
  with `n` read through `RETURNING INTEGER`, or in a condition computed in process above a filter that is sent, Calcite
  answers the rows the rest decides;
- **beside a request the facts graph decides not to send** (`CosmosQuery.SendsNothing`), the adapter answers no rows
  without reading the value, where Calcite's own plan, reading the container's rows, fails;
- **where the adapter's plan reads it over fewer rows than Calcite's**, the adapter answers where Calcite fails: in a
  condition computed in process above a request none of whose rows reaches the reading, and in a `DELETE` of one
  partition sent as one request, which reads none;
- **where the text leaves out an interval that does not end in a month**, the adapter answers where Calcite fails, over
  a null or a value of another class whose value something reads, as `CAST(? AS INTERVAL DAY) = INTERVAL '1' DAY` does:
  Calcite's code reads one only there and not in a null test, and the bind, which is not told which, converts none
  (`CosmosQueriesTests.AParameterTheTextLeavesOutFailsOnlyWhereCalcitesCodeReadsIt`).

**The proper fix** is the request decision reading the bound value, which could keep in Calcite whatever reads a value
it cannot convert, so that the statement answers where no row reaches the parameter's reading and fails where one does,
as Calcite's own plan does. No stage plans it. Each is rare: a value of the parameter's type is the ordinary case, and
the ADO.NET driver refuses a string that spells no number bound to a `BIGINT`, and a NaN bound to a `BIGINT`, an
`INTEGER` or a `DECIMAL`, before the statement runs (`Calcite.AParameterIsConvertedToItsTypeWhenRead`,
`Calcite.ANonFiniteDoubleParameterRaises`).

### A NaN or an infinity bound fails where Calcite answers — *small, a bridge, and the fix is not planned*

A NaN or an infinity bound to a numeric parameter is a value Calcite cannot convert, above. Two more reach the bind. A
finite value can become an infinity in the conversion: through Calcite's own driver the string `'1e400'` bound to a
`DOUBLE` parameter, or the double `1e39` bound to a `REAL` one, is +Infinity, which Calcite compares under every
operator and projects without failing (`Calcite.ANonFiniteDoubleParameterRaises`). And a parameter of type `ANY` or
`VARIANT` passes as bound, a NaN or an infinity included, which Calcite does not convert and may answer over; what it
answers against an `ANY` value is unmeasured. The Cosmos DB SDK writes a NaN or an infinity as the JSON string `"NaN"`,
`"Infinity"` or `"-Infinity"`, which the service reads as a string wherever the statement reads the parameter, so the
bind refuses one in every slot (`CosmosQueries.Bind`), as it refuses a lone surrogate, and the statement fails by name
over any input, where Calcite may answer. It is legality of encoding, a bridge. A constant Calcite's planning folds to a
NaN or an infinity is refused when it is bound, by the same test (`CosmosEncodable`), and computed in process, as
Calcite answers it. The ADO.NET driver hands Calcite a value past the type's range already converted to an infinity,
which Calcite's conversion refuses, so through it the two agree wherever a row reaches the parameter's reading.

**The proper fix** is the request decision reading the bound value, which could keep in Calcite whatever reads such a
value, and answer a statement over no row with none. No stage plans it.

### A row count past 2,147,483,647 is sent as 2,147,483,647 — *small, an assumption*

The statement writes `LIMIT 2147483647` for no limit beside an `OFFSET` alone (`CosmosQueryBuilder`), and sends a
`FETCH` or an `OFFSET` count past 2,147,483,647, a literal's or a parameter's, as 2,147,483,647 (`CosmosRowLimit.Rows`),
where Calcite takes or skips rows by the whole count (`Calcite.ARowCountIsTakenToItsCeiling`). Both rest on no request
reading or skipping more documents than that, which nothing measures: over more, the statement stops where Calcite
goes on. How large a count the service and the SDK accept is not measured either; measured, a count up to that bound
could be sent as it is.

### The numeric forms stop at whole numbers — *small, and deliberate*

A fixed-point decimal spelled as a string — `^[0-9]{5}\.[0-9]{2}$` — is injective and its lexical
order is numeric order, by the same argument the padded integer uses, so it belongs beside them. It
is not built because it needs a second dimension on the form (a scale as well as a width) and its own
rendering, and nothing has asked yet. The approximate types are a different matter and are refused on
purpose: a stored spelling maps to one `DOUBLE`, but a `DOUBLE` maps back to many, so a literal could
not be written into the container's shape without changing which documents match.

The stored-number disjunct a lowered equality carried beside a declared string is gone: a declared
`type: string`, or a sibling's kind declaring one, makes `label = '30'` exact from the stratum it is
rendered from, and the oracle's rendering preimage meets a declared string down to the string.

### Facts about array elements — *small, and a geography's proof waits on it*

`JsonDocumentPath` carries property names only, so `items` and `prefixItems` state nothing. The
path model has room for an element segment and `ARRAY_CONTAINS` and the traversal are the rules that
would read one. Not built because nothing asks yet, and a path model that admits an index has to
answer what `$.tags[0]` means against a fact declared for `items`.

**The element a traversal yields waits on it for casts.** The correlate rule's question reads that element as a path of
its own, an instance of every element of its array (`DESIGN.md`, *An element a traversal yields is a path of its own*),
so what `items` would state of `Each` reaches it with no further rule. Until then `Each` holds nothing, and a cast of
the element may raise under every declaration, whatever `items` says: `kind = 'B' AND ((kind = 'A' AND CAST(u.t AS
INTEGER) = 1) OR (kind = 'B' AND u.t = 'x'))` (a1) keeps its `WHERE` above its traversal, and its request reads every
document (section 10, *A `WHERE` the correlate rule leaves above an `UNNEST` or a lateral that Calcite evaluates sends
none of its conjuncts of the document*). Reading `items` at `Each`, `prefixItems` at `Index`, `minItems`, `maxItems`,
`uniqueItems` and `contains` is about 180 to 220 lines, 300 of tests and four claims, and no rule. What a traversal
written `WITH ORDINALITY` yields is Java's rendering of an element, which what `items` states must not reach unless the
element is read through a reading of that rendering; it reads nothing while no row names that form (section 10, *An
element of a type or a form no row measures reads nothing*).

**A geography's proof is the one reader that asks now.** `CosmosGeographyForms` reads a subschema's
`minItems`, `maxItems`, `prefixItems`/`items` and its elements' `minimum` and `maximum` itself, a second
reader of the schema and a derivation in C# of "the service will measure this value"; it reads `type`,
`required`, `const` and the bounds through `JsonSchemaFacts`' own readers. What has to move: the schema
reader states the element facts — `prefixItems` as `Index` paths, `items` as `Each`, the counts as
`minItems`/`maxItems` and the elements' bounds as `lo`/`hi`, all of which the theory already has — and a rule
of the theory derives the geography from a pinned `type`, both members present, and the coordinates' counts
and bounds, the measured ranges (±180 and ±90, `CosmosGeographyValidityMeasurementTests`) stated as data.
Then `CosmosGeographyForms` goes. Not done in the review of `feature/allowable-orders`: it needs the element
segment above first.

### The keywords still not read — *small each, and none of them blocked*

`additionalProperties`, `patternProperties` and `propertyNames` constrain paths that cannot be named
in this path model. `minimum`, `maxLength` and the rest are bounds, and no claim in the model is
about an interval — adding one means adding the rule that reads it at the same time. A `$ref`'s
sibling keywords are dropped where they would only add a claim, which is Draft 7's rule and conservative
under 2020-12.

### A point read on a discriminated container — *done, by #92 rather than by anything here*

Written down because this branch's design note called it blocked and it is not. A point read applies
no predicate, so `TryExtractPointRead` refuses any conjunct that is not an `id` or partition-key
equality — and the discriminator conjunct that licenses a guarded fact is exactly such a conjunct, so
the chain used to end one step early at a routed query.

`CosmosPointReadSplitRule` closed it without relaxing that standard: it *partitions* the conjunction,
so the pinned equalities reach the read and the discriminator is held back and applied above. The two
features compose without either knowing about the other — by the time the rule runs, a lowered
comparison is an ordinary string equality. `ALoweredComparisonUnderAGuardStillReachesAPointRead` is
the proof.

### The fan-out measurement — *the number the whole feature is priced on, and it is not taken*

What a declaration is worth was measured on a serverless container with one physical partition, which
prices the index question and not the routing one: 33.55 RU read whole, 3.12 with a schema-free
weakening, 2.82 exact, 1.00 as a point read. The case-insensitive form **used the index**, so most of
the saving is in pushing anything at all.

What is unmeasured is the fan-out, which is where the exactness should earn a large number: on a
container with several physical partitions, `WHERE c.pk = '<lower>'` against
`WHERE STRINGEQUALS(c.pk, '<UPPER>', true)`, in RU and partitions contacted. It needs a provisioned
container above the throughput at which Cosmos splits; the probe account is serverless and cannot
answer.

### One smaller one

- **A schema carried by reference** rather than inline. Inline is the right default and the manual
  says why, but a long schema buries the operands beside it, and a path or URL wants deciding — a URL
  being a fetch at schema registration.

### The fact reasoning on Eggnog — *done; what is left is below*

[Eggnog](https://github.com/alethic/eggnog) (`Eggnog` on NuGet, pinned at `1.1.1`, MIT, no dependencies) is
the engine. It is an egglog-style e-graph with scopes, lattices and case splits, built for this adapter. The plan
of record is in its repository, as
[`docs/history/cosmos-integration.md`](https://github.com/alethic/eggnog/blob/eda0c61973cb1e41fc0d9994af3e013a9252c4bd/docs/history/cosmos-integration.md)
(revision 2, read here at `eda0c61`). This entry records where the adapter stands against that plan.

**What is built.**
- **The theory is under `Facts/Saturation/`,** internal to the adapter, and its tests are the adapter's. Its
  `README.md` is the catalogue. `DESIGN.md`, from *The theory of JSON, in layers* through *Generations, and what a
  question costs*, is the record.
- **The Horn closure is gone,** with the exclusion table. `JsonFactTheory` compiles a declaration into a frozen
  context; `Derive` saturates a query's established facts beneath it; `JsonFactSet` reads the answers back. The
  public API is unchanged, and `ClaimsFor`'s two scans became questions: `HasOneScalarType` and `TryGetValue`.
- **Generations.** One graph per schema object and generation, retired at a million interned values or half its ids
  or epochs (g07). Each query
  context is remembered per declaration for the next 256 established sets, and released once nothing holds it.
- **The graphs are the schema's, and nothing else's.** Each schema object's `CosmosReasoning` holds its generations
  and the service's facts bound to them, and each bound theory its oracle; a theory bound to none compiles nothing and
  says so. `JsonFactGenerations.Default`, its binding table and the oracle's own generations and table are gone, and
  with them the pin the binding table's static key put on every factory schema's graphs. A host's schema, or a table
  built alone, now compiles its own declarations: its first plan pays that compile, as the rule asks. No static holds
  what a question taught (`CosmosFunctionBodies.Paths`, the last, is parsed per call since #243), and
  `CosmosStaticsTests` keeps it so: every static field of the adapter is classed with its
  reason, and one not classed fails; a static's type is followed through the fields it can hold, its value walked
  after a schema has worked and gone, and each weak table names the test that finds it released.
  `CosmosConstraintCompiler`'s table, keyed on whatever type factory a caller passes, is weak on the table too, and
  `CosmosFilterStatement`'s, keyed on whatever condition a caller passes, weak on the container, so a long-lived
  factory or condition keeps none.
- **The extractor states `Present` beside every comparison** (F4's query half). The schema reader states it in
  four guards (F4's other half): a discriminated branch, an `else`, the object branch of a nullable union, and a
  nested `not`.
- **Fixed on the way:**
  - F3: absence is no longer a contradiction;
  - F2: an equality with text a number renders as is no longer read as a stored string;
  - F5: `ReferenceEquals` on a struct.
- **Gaps closed**, each with a control, in `CosmosDeclaredFactPlanningTests.Gaps.cs`:
  - gap 1, `kind IN (…)`, by a query split;
  - gap 2, a disequality narrowing a domain;
  - gap 3, an `anyOf` of enums, by one `(OneOf, OneOf)` row in `JsonFact.Entails`, the meet's;
  - gap 4, a range beyond a declared `maximum`, and gap 5, a range outside an integer `enum`. `JsonSchemaFacts`
    reads `minimum`, `maximum` and both spellings of their exclusive forms as `LowerBound` and `UpperBound` claims,
    which bind numbers only. The extractor reads a comparison through a numeric cast as the window
    `PredicateAtom`'s numeric cast states (`CosmosNumericWindow`'s until g19), which S states and does not send.
- **F10's window, asked of every comparison.** The window states a side only where the cast's saturation limit
  fails the comparison, where it used to ask that of an equality alone. No literal reaches the window with a
  bound beyond the opposite limit today: Calcite widens the cast to compare one, a cast of a cast the loader reads
  as opaque, so nothing is sent for it (`ACastTheLoaderReadsAsOpaqueSendsNothing`).

**The gate is the adapter suite and the theory's soundness oracle**, not agreement with Horn. Horn's known wrong
answers (F2–F4) are not the specification. The oracle covers stored forms, extension claims and numbers no decimal
holds. Three bugs planted in what was added were each caught by it.

**What is left, roughly in order of value.**
- **A bound from a comparison on a typed path** — *small, half measured.* `c.price > 500` over a promoted
  `VARIANT`, or `JSON_VALUE(… RETURNING INTEGER) > 500`, states only that the path is there. A bound needs the
  comparison to keep the stored number on its side of the constant. For a `RETURNING` that asserts it is now
  measured: it converts nothing, so a row it keeps holds a number on the comparison's side of the literal
  (`EachNumericOrBooleanReturningAssertsItsClassButDecimal`). `DECIMAL` parses, and states its window already.
  Calcite's ordering of two `VARIANT`s of different numeric types is still unmeasured.
- **A bound inside a condition** — *small.* An `if` naming a `minimum` is not read, which drops its `then`. The
  theory's rows have no bound atom yet.
- **The other bounds** — *small each.* The theory has `minLength`, `maxLength`, `multipleOf`, `minItems` and the
  rest, and the adapter has no claim for them, so the reader states none. The lengths have a reader waiting:
  `REPEAT` and `REPLACE` ask one of their operands (above, *A string function pushes only where its characters are
  proved*).
- **Gap 1 spelled per kind** — *done.* `(type = 'park' AND …) OR (type = 'map' AND …)` proves what both kinds
  declare, by the predicate oracle's split over the arms, which the rewriter asks; a UUID comparison beside it is
  lowered (`CosmosPushdownProbeTests`' "each kind spelled per arm", held to Calcite by `CosmosDifferentialTests`).
- **The schema reader emits splits rather than a meet** — *large.* A hidden discriminator per undiscriminated
  `anyOf` (`JsonPathSpec.HiddenNamed`, the plan's §2.6), and the discriminators and conditional rules stated
  directly. `JsonSchemaFacts.Meet` and `JsonFact.Entails` then go. `Meet` is quadratic in a `oneOf`: 7.5 s to read a
  33k-rule schema and 76 s at 109k, against 0.8 s to compile one into the theory. At that size the reader is the
  bottleneck. **It is also where facts are still combined outside the theory, against the owner's rule**
  (`DESIGN.md`, *Characters, a fact of the theory*, *What is left in C#*), and this is exactly what has to move:
  - `JsonSchemaFacts.Meet`, which keeps a claim of every kind — a type, a domain joining the branches' constants, a
    bound, a form, characters stored and written — where every branch entails one, by the rows of
    `JsonFact.Entails`, which read a value's type through `JsonScalar.Type` beside the theory's `JsonValues.TypeOf`;
  - `AdmitNull` and `NullableBranch`, which widen every fact of a nullable union's one branch to admit the null —
    a type to its `OrNull`, a domain by a null, a presence and a geography under the union's presence and
    non-null — and which are a hidden discriminator with a null case;
  - and with them `JsonFact.Entails` itself, which nothing else asks.

  Stated as a hidden discriminator's cases, the theory's lift joins what the branches say as it joins a
  discriminated union's, and widens nothing by hand. Not done in the review of `feature/allowable-orders` because
  it is the reader's rewrite the plan sizes as *large*, and every rule a union states would move with it.
  Population D draws its declarations as claims, so the meet and the nullable widening are fuzzed only by the
  schema reader's own tests; drawing some declarations as JSON Schema text through
  `CosmosSchemaRecognition.ReadFrom` would fuzz them end to end until they go.
- **The overlay restated the theory** — *done: retired on Eggnog 1.1.1, by the owner's decision.*
  `JsonFactOverlay` answered a stratum over a declaration with no conditional rule — every container that declares
  no schema — without opening a context, and to do it restated seven rules of JSON and the oracle's establishing
  rules in C#. The plan kept it until a schema-less question cost a millisecond or less through the engine; on
  1.1.1 one costs 1.4 ms at the median over the differential's statements and 4.9 ms over the corpus's. Retiring it
  costs about 0.12 s (3 %) on the corpus planned new and nothing planned again, and 1.1.1 without it is level with
  1.1.0 with it. The owner moved the line. Every stratum is the engine's context now.

  The corpus, the differential's 3,244 statements and the sort inventory's 17,107 plan alike with it and without,
  but they hold no clause beneath a scalar the filter pins, and the overlay derived what the engine did not there:
  a stratum mentions only what its conjuncts read, so `ORDER BY name.first` over `WHERE name = 'x'` asked of a path
  the engine was never told of, and 110 of 720 crafted probes planned otherwise, 30 sorts no longer pushed. A
  context's tables now tell it of a path the first time they are asked about one it has no term for
  (`JsonScopeTables`, `JsonContexts.Mentioning`), and the rule that a path beneath one holding no object is absent
  says so. Each of the 110 plans as it did beside the overlay, the inventory still plans as it did, and 78 more push
  what neither build did — a key beneath `id`, which the service states a string, or a path beneath a scalar a
  declaration states — each answered on the emulator as Calcite answers it. The corpus planned new costs what it
  did, 4.61 s against 4.60 s at the median of five rounds.

  What is left in C# of the facts about the documents is the meet and the nullable widening (above), a geography's
  proof (*Facts about array elements*), a disequality or a bound read off what a domain or a path's types leave out,
  and a predicate a context assumes read as decided before any run (*A verdict that rests on no run*, below)
  (`DESIGN.md`, *What is left in C#*). `PathValues.Normal` no longer restates the rules of JSON — the tables its
  lattice reads are already narrowed by them — and keeps only the fold of an exclusion into a known domain, the
  value's own spelling, which the lattice's laws need; and `JsonContexts.Decide`, a C# reading of a context's
  verdict on an atom that nothing in production asked, is the theory's tests' own (`ContextVerdicts`).
- **A verdict that rests on no run** — *medium, and it waits on the engine.* `StatementTerms.Judge` first asks
  `Node.Assumes`: a predicate the context assumes, or a conjunction of predicates it assumes, is always true there.
  That restates two of `PredicateRules`' Decide rules — *a predicate that holds true of every row is always true*, and
  *a conjunction of truths is true* — in C#, on purpose: a context whose run stops on a limit is discarded and its
  node reads its parent's, which assumed less, and an answer of *no* for want of a run is what made the split rule
  push a weakening under itself for ever (`DESIGN.md`, *What a context assumes, it has decided*). It is live through
  `CosmosFilterStatement.IsApplied` and `CosmosStatementScope.RedundantConjuncts`. What has to move: the verdicts of
  what a context assumes must survive a run that stops — a context opened in two runs, the assumptions and those two
  rules over them first, a run bounded by the terms assumed, frozen beneath the full run, so that an incomplete second
  run leaves the first to read; or an Eggnog that keeps a stopped run's sound part readable. Then `Assumes`, `Holding`
  and `Hold` go, and `Judge` reads every verdict off a context.
- **What a small declared container costs** — *medium.* Every declaration opens a context for every distinct
  established set, four a plan where the split rule fires, and one with no conditional rule — which every container
  that declares no schema has — does too, at a millisecond or a few each (*The overlay restated the theory*, above).
  Against the closure, on one workstation, a filter over a discriminated `oneOf` costs 19–26 ms a plan at two kinds
  and 25–34 ms at twenty, against 10–13 and 14–15; the engine is ahead at two hundred kinds (10 ms against 41) and at
  a thousand (23 ms against 78). The first plan in a generation also compiles the declaration: 0.4 s at two hundred
  kinds and 0.6 s at a thousand, against the closure's 65 and 190 ms. The plan's gate (§3.6) extends to these only
  as rules of the theory, as relevance is (`Facts/Saturation/README.md`, *A schema's conditional statements*): an
  established path no conditional rule's body reads, directly or through the path-dependency closure, cannot
  change an answer, and a gate that decided so in C# beside the engine would be the overlay again. The memo helps
  less than it might: four sets a plan, keyed by literal, fill 256 entries in sixty-odd distinct statements.
- **Interning bounded by the vocabulary, not the traffic** — *medium.* The plan's §2.1 renames a query's literals
  outside the declared vocabulary, which bounds interning and makes memo keys independent of literals. A generation
  is retired instead today, which bounds memory and not the rate of rebuilds.
- **Compiling off the planning thread** — *small.* A declaration compiles on the first question in each generation,
  on whichever thread asks: tens of milliseconds for a small schema, 0.8 s at 47k facts. The plan's §3.4 compiles and
  warms each declaration on a background worker, and swaps a generation only once every declaration is ready.
- **One context per declaration, not per container** — *small.* An account schema applies one declaration to a
  container in every database, and each still compiles its own.
- **`PredicateRules` defines under one lock for the process** — *small.* `PredicateRules.Of` locks its static table,
  keyed weakly on each graph's `JsonRules`, so every schema's first question in each generation waits on every
  other's definition. The table holds nothing past its graph; the lock is the shared part. A lazy field on
  `JsonRules` would take both away.
- **Run limits** — *small.* A query's run stops on contradiction and otherwise has the engine's defaults: 10,000
  iterations, 64 cases, a split depth of 4. The plan's §3.8 proposes limits per profile, measured on a corpus.
- **The declared differential corpus** — *medium.* The rows the service returns for a pushed plan, against an
  in-process evaluation of the same query, over containers with schemas. The plan's step 1, still owed.
- **A fatal crash inside Eggnog's join run** — *unknown size; seen once, on Eggnog 1.1.1.* A whole-suite run of `main`
  offline on net8.0 died after 52 minutes with *Fatal error. System.AccessViolationException: Attempted to read or write
  protected memory*, at `Eggnog.Relations.JoinRun.RunFusedScan` beneath `Eggnog.Scope.Run`, reached from
  `RenderingBundle.Run` through `RenderingOracle.Ask` and `CosmosFilterSplitRule.Admitted` in
  `CosmosProjectResidualRule.matches`, while planning `CosmosPlannerTests.ANegatedComparisonStillPushesItsDefinedness`.
  The process wrote no result file. Four other whole-suite runs, the next on the same build among them, passed that test
  in under a third of a second. A test job that meets it ends with that line and no result, so a red run whose log ends
  there is this crash, not the change under test. What closes it: an issue on alethic/eggnog with the stack, argued from
  Eggnog's own behaviour; nothing here changes Eggnog.
- F7, alias-blind consumers, wants the tests over `CosmosUnnest` aliases the plan names.
- F9, documentation drift, wants re-reading against what is here now.
- **What Eggnog adds beyond the closure** — *large, each its own decision.*
  - The rewriter as extraction under an RU cost.
  - Path equality for `CHECK`. The theory has it: a union of two path terms.
  - One context shared between the implementation plan and the execution plan.

**Pin the exact Eggnog version as Calcite is pinned.** It is a single-maintainer prerelease whose public surface is
pinned by a test and only grows. A wrong lift drops rows with no error, which is the same blast radius as a wrong
schema (*A declaration is trusted*).

### The predicate oracle — *in the planner; what is left is below*

Eggnog decides what is true, the host what is written and what is legal, Volcano which plan. The oracle was built
and measured in shadow (Stage 1), and now answers every question the planner asks of a fact: the filter rule's whether
it pushes whole, the implementor's rendering, the split rule's which conjuncts push and which weakening, the rewriter's
contradiction, deletion and lowering, the translator's every question of a type; the clauses after a filter, what a
statement pins and whether a read answers it, and a self-join's and a lookup join's keys. `JsonFactTheory.Derive`, the
second engine for what a filter establishes, is gone: the theory states its declaration and compiles it for the oracle,
and the test assembly keeps a reference evaluator of established facts for the theory's own tests. Every scope a
question reads is a row of the licence table, a translator is always handed the facts it reads, and each converter
rule reads only its own container. `DESIGN.md`, from *Predicates as facts: the oracle* through *How the oracle is
checked: population D*, is the record; `Facts/Saturation/README.md` is the catalogue.

**What is built.**
- **The typed IR's predicate subset** (`Facts/SqlPredicate.cs`) and its loader (`Metadata/CosmosPredicateLoader.cs`):
  the text accessor, the raw value, `RETURNING`, the numeric cast and the cast to text as readings of their own;
  comparisons with a literal or a parameter, `IN`, `IS [NOT] NULL`, `IS_DEFINED`, `AND`, `OR`, `NOT`; everything else
  opaque. `RETURNING DECIMAL` is read as the translator reads it, and the constants a conversion is compared with by
  the loader's own `TryConstantNumber`, `CosmosNumericWindow`'s until g19 deleted it.
- **`PredicateRules`**, 45 rules and a split beside `JsonRules`. Every constructor is unextractable.
- **`CosmosOracle`**: a tree of contexts per statement remembered by digest, the strata, the licence table with the
  arm of a `CASE` and the rows a whole filter keeps beside the plan's rows, what a scope assumes read before any run,
  every stratum the engine's context, a schema-less declaration's too, and the planner's own graphs.
- **`CosmosFilterStatement`**: a filter as the oracle reads it, remembered against its condition node, and the
  questions each rule asks. `CosmosFactExtractor`, the split rule's two passes and its digest test of what is
  beneath, the rewriter's fact half and every `Derive` at a filter site are gone, and so are the translator's four
  questions of a type, now one.
- **The clauses after a filter** (`Metadata/CosmosRowFacts.cs`): a projection, a sort, a grouping and a lookup join's
  key read the last stratum of the filters beneath (L1), decided once by the rule and carried on the node it builds.
  Calcite's pulled-up `IS NOT NULL` (`FindNonNullFields`) and the `Derive(null)` at each site are gone. A `DISTINCT`'s
  key binding, which another node asks on its own walk, reads the declaration.
- **Pins** (`CosmosPartitionKeyExtractor`): `Present` and one value, of every conjunct for routing and a row count and
  of the pins alone for a point read, a batch and a whole-partition delete, every other conjunct `Always` there. The
  extractor's hand reading of equalities, its declared seed and its "says nothing else" walk are gone.
- **The self-join's two documents**, the part of Stage 4 that fell out: a constraint's predicate decided `Always` in
  each side's statement (`CosmosFilterStatement.Proves`), where Calcite's `RexImplicationChecker` over abstracted
  terms decided it; a key's faithful reading asked of what both sides' filters establish, the oracle's split over
  their disjunction.
- **Tests**: the oracle's unit tests; `CosmosOracleReplayTests`, the family's defects answered by the general rules
  through the planner's statement, two of the shadow's rows corrected; the population-D checker and the planted-bug
  suite, asking the arm and the whole filter's licences too; and the kinds container in `CosmosDifferentialTests`,
  holding what the oracle pushes that the planner before it did not to Calcite on the emulator.
  `CosmosPushdownProbeTests` and `CosmosPlanningTimeTests`, explicit, put a change beside the commit before it.

**What is left.**
- **Text sorts the rows' facts give the service are ordered by code point there** — *the open defect in section 4,
  widened.* A key a filter proves present sorts under Calcite's own placement, and a kind's string as a declared one
  does; three divergences record it. The decline waiting on that decision is one place, the text exception of
  `IsReadAsStored`.
- **A batch of point reads lost to a pushed `DISTINCT`** — *small, a cost-model choice.* Corpus row P21, `SELECT
  DISTINCT category … WHERE category = 'bikes' AND id IN ('1', '2')`, read the two documents and de-duplicated in
  process on `main`; with the grouping reading the rows the filter kept, the `DISTINCT` pushes, and Volcano prefers
  one routed query with it to the batch. The rows are the same. Pricing `ReadMany` below a query where it reads a few
  ids would bring the batch back; nothing measured says which is cheaper for two documents.
- **The atom's readers are strings** — *small, no behaviour.* `typed:T`, `cast:T:inner` and `param:T` are strings the
  rules carry, and a column, a typed reading's type, a cast's target and a parameter's type are parsed back out of them
  (`PredicateAtom.ColumnOf`, `Columnless`, `Outermost`, `ParameterTypeOf`; `CosmosRendering.ReadReaderKinds`), restating
  the IR's `SqlValue`; a reader registered as a record value would state them once. No evaluator is chosen by the
  spelling: a row names it and its type.
- **A `DISTINCT`'s key binding reads the declaration** — *small, and it waits on the statement node.* The binding is
  asked by the sort's rule on its own walk and again at implementation, so only what holds of every document answers
  alike on both; a key only the filter proves present binds nothing, and a sort over the `DISTINCT` stays in process
  (`CosmosDeclaredFactPlanningTests.ADistinctBindsItsKeyByTheDeclaration`). A statement node carrying the scope it
  was decided in (#148) lets it read the rows.
- **A value aggregate over a path the filter proves present** — *small, a pushdown not taken.* `SUM`, `MIN`, `MAX`
  and `AVG` push only over an input the plan types non-null (`CosmosAggregate.CanImplement`); the service answers
  undefined where one row's value is null or absent, so `WHERE x IS NOT NULL` would settle it as it settles a sort's
  null placement, and needs a type too (the null class `CosmosServiceOrder.Extreme` reads, and the number the
  aggregate reads). The grouping reads L1
  already; the calls do not.
- **Deletions inside a conjunct** — *small, and the measurement says not yet.* The rewriter deletes whole conjuncts,
  one at a time, and the shadow found 2,263 `CASE` conditions on the hierarchy that a sibling conjunct states.
  Measured with a prototype that took a `CASE WHEN p THEN q ELSE FALSE END` as `q` where the kept siblings assume
  `p`, read off the scope's premises with nothing opened: asked 624 times over `MapLinks` and 1,776 over
  `MapLinksByMapName`, and taken none. So the copies are in shapes the flattening does not take apart — a `CASE` of
  more than one arm, or one reached through a comparison or a null test, as the hierarchy's discriminator column is
  written; not attributed further — and taking them wants a general arm selection in the rewriter. Not built.
- **Two orderings lowered on each other** — *small, and a declaration has to be built for it.* The rewriter lowers a
  comparison onto its stored form by what its siblings establish (L3, of the conjuncts the deletions keep). An equality
  lowered so is a strengthening — a stored spelling that matches is a value the cast reads as the literal — but an
  ordering is not: text past the stored form's bound need not be a value of the form at all. So two conjuncts whose
  facts each prove the other's stored form could each be lowered on the other, and a row both originals drop pass both
  lowered forms. It wants a declaration in which each path's form hangs on the other's value, which nothing in the
  corpus or the tests has; the strata would settle it as they settle rendering, an ordering lowered only on the
  conjuncts lowered before it.
- **The translator over the IR** — *large, Stage 3a's other half.* The numeric window was `CosmosNumericWindow`'s and
  the atom's both, agreeing through one reading of the constant. Since g19 it is the atom's alone, which S states and
  does not write (O7, below), and the constant is the loader's; a translator over the IR would write it from there.
- **What the checker does not reach yet** — *small each.*
  - **The raw readings against Calcite.** A `VARIANT` is the adapter reader's, so C2 needs the reader's
    materialisation of a document, or the emulator; until then the evaluator draws them from the table, which tests
    the reasoning over those rows and not the rows.
  - **The generator's declarations are flat**: one discriminator, five paths, one of them nested; no array
    elements, forms, extensions or path equalities. C5 compares nothing where nothing was unioned, so only a planted
    union has exercised it.
  - **The corpus as population D's workload.** The 78 planner statements, loaded, over documents drawn from
    `PlannerSchema`'s declarations, is the C5 run the plan asks for per PR.
- **What a new statement costs** — *small, and the lever is known.* Measured with `CosmosPlanningTimeTests`, Debug,
  interleaved with `origin/main` (`1a55518`) on one busy workstation, six runs of the corpus and three of the
  hierarchy; a run's own spread is as wide as the difference, so read the medians:
  - **The corpus, each statement new** (78, planned and implemented over containers kept between statements): 8.8 s
    in all on `main` and 11.3 s here; p50 53 ms against 59 ms, p90 203 ms against 360 ms. Planned again it costs what
    it did, 5.3 s against 5.4 s, p90 84 ms against 74 ms.
  - **The self-join hierarchy is faster**, through a connection: `MapLinks` 9.1–9.7 s on `main` and 8.0–9.4 s here
    over containers built for each plan, 9.2–9.6 s and 6.9–7.6 s planned again on one connection; `MapLinksByMapName`
    9.0–10.6 s and 7.1–8.3 s, 8.5–10.0 s and 7.2–7.5 s. Stage 1 projected half a second more. Not measured apart, the
    likely reason: a filter is read once per condition node and Volcano matches one node many times, where `main`
    extracted and derived its facts afresh at every match.
  - **Where the new statement's cost lands**: statements of many conjuncts over a path the declaration states.
    `Filter.DeepConjunction` costs 0.1–0.3 s on `main` and 0.7–1.0 s here, `Composite.TenantFunnel` about 0.1 s and
    0.2–0.4 s. Timed inside, over the six plans the test makes of each, nearly all of it the first,
    `DeepConjunction`'s oracle is 0.19 s of redundancy, 0.16 s of contradiction, 0.14 s of strata (0.10 s of it the
    translator) and 0.14 s asking whether a weakening is applied; `TenantFunnel`'s is 0.30 s of redundancy. Each
    leave-one-out child of a redundancy question is a context opened for its verdict (read off the overlay first,
    when this was measured; it is retired). Eggnog 1.1.1, whose idle rules allocate nothing, makes each cheaper:
    14–39 % at the median for a schema-less one.
  - **The clauses, the pins and the keys added nothing the runs can see.** Interleaved with the commit that moved
    the clauses (`115ad32`), the pins planned the corpus in 9.4–14.2 s against 12.6–14.6 s, three runs each, and the
    pins and the self-join the hierarchy in `MapLinks` 5.4–6.3 s against 5.6–6.3 s and `MapLinksByMapName` 5.8–7.0 s
    against 6.0–7.0 s, two runs each (p50s over five plans). The whole stage against `origin/main`, on a workstation
    another suite was loading: the corpus new 5.2–11.4 s on `main` and 8.3–13.6 s here, medians 7.6 s and 9.3 s, p90
    168 ms against 235 ms; planned again 4.0 s against 4.5 s; the hierarchy's p50s 3.5–12.1 s on both, which no
    difference survives.
  - **The review's follow-up cost nothing the runs can see**: rules scoped to their own container, every scope the
    licence table's, a deletion asked beside what reaches the service, required translator facts. Interleaved with
    the review's tip (`14d6d46`) rebuilt, four runs each: the corpus new 4.33–4.53 s there and 4.24–4.61 s here, p50
    20–22 ms against 17–19 ms, p90 130–150 ms against 157–164 ms; planned again 1.99–2.09 s against 1.89–2.08 s. The
    hierarchy here, three runs, planned again on one connection: `MapLinks` p50 2.8–3.2 s, `MapLinksByMapName`
    2.8–3.1 s; over containers built for each plan 2.9–3.3 s and 2.9–3.6 s. (A first build of the tip in a fresh
    worktree planned the corpus new in 2.5–3.1 s, and rebuilt in the same worktree in 4.3–4.5 s; unexplained, and not
    the follow-up's, which the rebuilt tip matches.)

**Decided conservatively, and worth deciding properly.**
- **A row Calcite raises on** is no truth value: it supports no verdict, and an assumption establishes nothing about
  it, which is the `RETURNING` asymmetry. The refinement order between an error and an answer is still to settle.
  The connectives do not model a raise — a conjunction with a never-true arm is never true whatever its other arm
  does — so the checker holds a raise to the atom rows and lets a verdict stand over a row Calcite fails on. Settling
  the order settles which of the two is to be tightened.
- **Two `VARIANT` numbers** are never decided equal: Calcite's comparison across numeric types is unmeasured.
- **An ordering over a rendering** is TRUE or FALSE and no finer: Calcite's string order is unmeasured. The evaluator
  orders text as Java's `compareTo` does, and `IrEvalCalciteTests` agrees over the values it draws; a measurement in
  `Measurements/` would let the table read it.
- **`NOT` of what is only ever UNKNOWN** is not decided to keep nothing. A fourth verdict, never-false, would decide
  it, at six connectives more.
- **A literal under a cast to `FLOAT` or `REAL`** is not read, the cast changing it; nor a `DECIMAL` cast that drops
  its scale, except against `RETURNING DECIMAL`, whose atom knows the literal moves.
- **`CASE`, `LIKE` and the string functions** load as opaque.

### Constraints beyond `UNIQUE`, and what the self-join merge does not reach yet

Built in #177: `CosmosConstraintSet`, constraints written as SQL DDL (`UNIQUE (expr, …) [WHERE p]`, compiled
by Calcite against the container), the ones the service and the container definition state, a model's
`constraints`, and `CosmosSelfJoinRule` reading a join of a container to itself on one as one read. `DESIGN.md` under *A constraint says what holds
across documents* and *A join of a container to itself* is the record.

- **`CHECK`, a constraint relating two paths of one document** — *large.* `CHECK (data.id = linkId)`,
  under a `WHERE type = 'Link'` or written into the predicate. Refused by name today. Checkable per document, so the same trust as a schema rather than a `UNIQUE`'s. Two
  consumers: a join equating `data.id` then equates `linkId` too, which with `UNIQUE (pk, id)` and
  `id = 'Link$' || linkId` makes an integer key held at all three provable with no claim about pairs of
  documents; and facts carry across the paths. It wants path equality in the fact theory, whose atoms are `(path, claim)`
  today — and path equality is also what would let a contradiction like `foo = 1 AND bar = 2` over
  `foo == bar` be decided.
- **A contradiction should send nothing** — *done.* A statement whose `WHERE` the oracle says keeps nothing, and
  fails on no admitted document, is pushed as any other and not sent (`CosmosQuery.SendsNothing`), and it
  sends no request in any host.
- **A partition key pinned by both sides makes `id` alone unique** — *medium.* Both sides proving
  `pk = 'X'` puts every candidate document in one logical partition, where `id` is unique. A filter that is
  a function of the query rather than a constant, so it does not fit a `UNIQUE`'s fixed predicate and wants
  its own case beside the constraints.
- **More faithful readings of a stored key** — *small each.* A declared expression key covers a join it is
  computed from, but a stored-value key — every derived one — is covered only by text or a `UUID` cast.
  `CAST(… AS INTEGER)` over a path declared integer would count, and so would a concatenation such as
  `linkId || '/' || id`, injective because an `id` cannot hold `/`, which would give a single-column key the
  service proves.
- **Semi and anti joins** — *small.* The substitution answers them: `σ(F ∧ M)` and `σ(F ∧ NOT M IS TRUE)`.
  Nothing has asked for them.
- **A page under an inner join** — *small.* #192 takes a page after a left join, which keeps every row of
  it. An inner join keeps every row too where the page's own filter implies `M` — a link view joined to a
  body view whose filter it already proves — and the oracle can say so (`CosmosFilterStatement.Proves`);
  until then it stays a join.
- **A filter through merged views, in the shapes #183 did not take** — *small each.* `CASE WHEN p THEN q
  ELSE FALSE` becomes `p AND q` once `q` cannot raise, which is the shape a host's simplifier leaves; a
  comparison over a merged column, directly or through a strict expression, is brought to that shape
  (#189). Left as it was: a `CASE` of more than one arm, whose later arms need `NOT p IS TRUE` beside
  them.
- **A distance from a merged column at the service, bare** — *small, once one of two things exists.*
  #189 pushes `p AND (p ? ST_DISTANCE(…) < d : false)`: right, and narrowed by `p`'s index, but the
  spatial index does not serve a distance inside a ternary. The bare `p AND ST_DISTANCE(…) < d` is the
  same rows at the service and unsafe only as an in-process recheck, the arm's constructor raising over
  an object that is not GeoJSON. Either a translator told it is writing a filter's positive position —
  where the two are one — or an unconditional declaration that the path holds a geography, which makes
  the arm unable to raise, would license it.
- **How a legacy container's system partition key is reported** — *measurement.* Believed to be
  `/_partitionKey`, which its documents do not hold, so `UNIQUE (_partitionKey, id)` is stated — true,
  and never matched — where `UNIQUE (id)` would be. Measure against an account holding one.
- **Whether absent and null partition key values are one partition on Azure** — *measurement.* One on the
  emulator (409 on a second `A`). Nothing depends on the answer; DESIGN.md says what is measured.

---

## 7. Row model and types

- **A typed column over a document path — *rejected; written down here so it stops being
  reopened*.** The question was whether a caller could declare paths and types — a `columns` operand,
  or the container's computed properties — so that the planner could see a type where a document path
  gives none. The answer is no, and it has been given more than once. The row model is the document
  column, `DOC`, and a query has to work directly off it; a surface that asks the caller to describe
  the documents before querying them is the thing being avoided, not a feature that is missing.

  **What replaces it is the service's own type predicates.** Cosmos will say what a value *is*, per
  row, at query time — `IS_NUMBER`, `IS_INTEGER`, `IS_STRING`, `IS_DATETIME`, `IS_NULL`,
  `IS_DEFINED` — with `IIF` to act on the answer, and a shape check is constructible on top of them
  out of `LENGTH` and `ENDSWITH` where a parse check is too weak. A guard is *stronger* than a
  declaration, because it is evaluated against the document rather than promised about it; and where
  a guard partitions the rows rather than filtering them, the toolbox model in `DESIGN.md` admits a
  statement for each side. The worked form is in section 4 under *Rewriting a typed comparison into
  one the service can evaluate*. Each item that once named the declaration as its blocker still
  needs its own measurement. None of them needs a type the caller states.

  **The sort key is no longer one of the four.** A nullable sort key is reachable when the query
  itself removes the nulls, over any document path: the sort reads what the filter beneath
  establishes off the predicate oracle (L1), which reaches the path the filter reads whatever projects
  it. Calcite's metadata layer reached it only through a column — `RelMdPredicates` carries a
  predicate through a projection only where the projection is a `RexInputRef` — and the account this
  entry gave of what a declared column would buy, Calcite's predicates, nullability, keys and
  distinctness working over a reference, is now the oracle's to give, over paths. Recorded in
  `DESIGN.md` under *Ordering is a total order over JSON types*.

  **Paging a view by one of its own columns is the fourth thing it would buy, and the one with a
  measurement behind it.** A cast to text now projects — the value is sent as it stands and rendered
  as it is read — so a view's columns push and the statement stops carrying whole documents. What
  does not push is an `ORDER BY` over such a column: the rendering is not the path, and as text `10`
  sorts before `9`. Nor could the rendering be put into the clause instead — measured, the service
  answers `ORDER BY ToString(c.x)` with 400, error 2206, *"ORDER BY item expression could not be
  mapped to a document path"*. So a page ordered by a cast column reads every matching document, and
  the only thing that would change it is a column the sort can name — which is the surface this
  section declines. A standing cost of the row model, then, rather than an open item. See
  `DESIGN.md` under *Projecting a cast to text is a reading, not a translation*.
- **A column with no reading is refused while the plan is made** — *built, and the list it guards is
  worth reading.* `CosmosJson.CanRead` says what the reader covers; a projection of anything else is
  declined and a row carrying one is refused, so a failure that used to arrive as a truncated `200`
  arrives as a statement that does not prepare. Nothing reachable is refused today — `GEOMETRY` was
  the one live case and #149 gave it a reading — so what this holds is the boundary.

  **What is outside it**, from `EveryTypeAgreesWithWhatCanReadSays`: the thirteen `INTERVAL_*` types,
  the four unsigned integers, and `TIME_TZ`, `TIME_WITH_LOCAL_TIME_ZONE` and
  `TIMESTAMP_WITH_LOCAL_TIME_ZONE`. The last three are the ones worth a second look — `CosmosProject.IsStoredAsText`
  already names two of them as ordering candidates, so the adapter contemplates a type its reader
  cannot read. Neither is reachable, because nothing renders a cast to one; the pair is recorded
  because the two halves disagreeing is how #149 happened.
- **Binary** — *small.* `BINARY`/`VARBINARY` read base64 from a JSON string. Unverified against the
  service, because nothing in the test data is binary.
- **A null test through `RETURNING VARBINARY` is sent as the path's presence** — *small, soundness.*
  `JSON_VALUE(… RETURNING VARBINARY) IS NOT NULL` is written `(IS_DEFINED(c.t) AND NOT IS_NULL(c.t) AND
  IS_PRIMITIVE(c.t))`, the text accessor's null set, and `IS NULL` as its complement, declared or not and
  on both targets. Measured in process, the clause raises over a string, a number and a boolean alike
  (*Unable to cast … to type `ByteString`*), so the request answers rows where the query raises. An
  accessor typed `TIME WITH TIME ZONE` did the same until its type was read as a temporal one. The fix
  belongs to the accessor's reading: a `RETURNING` type with no reading tests, whose clause raises over
  every stored string, should not have its null test written as the text accessor's.
- **Temporal representation** — see *Temporal* above. The reading side handles ISO strings and epoch
  numbers; there is no *declared* basis for deciding which a column holds and there will not be one,
  so the basis is asked of the service per row.
- **Text that is not UTF-8 is refused by name** — *done; a lenient reading of a lone surrogate is the
  option left.* Measured on the probe account (`reports/verify-bytes.md` §2): Azure validates nothing about
  UTF-8 in a document body. Any sequence a client writes raw is stored, returned by every query and by a
  point read, and compared as written — a WTF-8 surrogate, a CESU-8 pair, `FF`, the overlong `C0 AF`, a
  lone continuation byte, in a value or in a property name (`Service.MalformedTextIsStoredAsWritten`). A
  lone surrogate written as a JSON escape is the exception, stored as U+FFFD
  (`Service.LoneSurrogateIsStoredAsReplacement`). The emulator refuses every such write, with a 403 or, on
  the image CI runs, a 400.

  Every reading refuses such a value with a `CosmosMaterializationException` naming the column or path,
  the document where the row says which, where in the value the bytes lie, and the bytes
  (`CosmosJson.Undecodable`; `docs/22-troubleshooting.md`). It used to fail with *"Cannot transcode invalid
  UTF-8 JSON text to UTF-16 string"*, which names nothing, mid-stream; and a projected `JSON_QUERY` answered
  each byte as an escaped U+FFFD without a word. The reader completing an order refuses them in its text
  keys too, and tells a `DISTINCT`'s repeat apart by the bytes. The failure is per decoded value, not per
  row or per partition: a statement fails exactly where a row carries the bytes into a reading, and one
  whose rows leave the value out is answered, in the same logical partition too. Every plan that is not
  pushed in full reads `DOC` for every document it scans, though, so one such document fails all of those
  over its container.

  **U+FFFD is no reading of them**, and was dropped as a candidate. The service compares the bytes as they
  are and counts a sequence by its lead byte: it ranks `80` and `C0 AF` below U+00E9, and says the raw
  document is not the one U+FFFD would make of it. Calcite would rank the replacement above every unit
  below U+D800, and call the two equal. The document column would stop being the text the service sent.

  **The option left, only if raw lone surrogates from other clients turn out to matter:** read a WTF-8
  surrogate (`ED A0`–`BF 80`–`BF`) as the lone UTF-16 unit it encodes, and go on refusing every other
  invalid sequence. It is the one lenient reading that agrees with the service: Azure ranks `ED A0 80`
  between U+D7FF and U+E000, where Calcite's UTF-16 order puts U+D800; `LENGTH` counts it as 1, as
  `CHAR_LENGTH` counts one unit; R1 already places a string holding a unit at or above U+D800 in the high
  band; and a Java string can hold one. A CESU-8 pair read so becomes the UTF-16 pair, which the service
  ranks as two surrogates and counts as 2. It needs a transcoder of its own, `System.Text.Json` having
  none, so it is not small. `FF`, `C0 AF` and a lone `80` have no such reading and must still fail.
- **A value nested 62 levels or more fails the statement that reads it** — *small; it fails, but for a type test of a
  text no request read, which answers wrong.* What the service sends is parsed at `JsonDocument`'s default depth of 64
  (`CosmosQueryExecutor`), and a page and its row take three of them. So a query reads a `DOC`, or the value of a
  `JSON_QUERY`, nested 61 levels, and at 62 raises `JsonReaderException`, *The maximum configured depth of 64 has been
  exceeded*, which names neither the column nor the document. `SELECT c."id"` over the same document answers, and
  Calcite's own `JSON_QUERY` reads 100 levels (measured on 2026-12-25, on EN20261123 and EN20261202). The fix is a
  larger `JsonDocumentOptions.MaxDepth` there, and at the other places that parse JSON at that default: the point reads
  beside it, `CosmosOrderedCursor`, and a write's `CosmosDocument` and `CosmosCursors`, which were read and not
  measured; and the in-process type tests (`CosmosFunctionBodies.Kind`), which take the refusal for an absent path.
  `IS_DEFINED` over a text of 65 levels in a `VALUES` is false already, and with the depth made larger everywhere but
  there, `WHERE IS_DEFINED(JSON_VALUE(c."DOC", '$.s')) OR JSON_QUERY(c."DOC", '$.o') LIKE '%zzz%'` drops a document of 71
  levels that holds `s` (measured).
- **A `JSON_QUERY` of a fragment holding a property name past 50,000 characters raises, where Calcite answers null** —
  *small; it fails, and any other accessor pushed over such a document answers a value where Calcite answers null.*
  Jackson refuses so long a name, and Calcite parses the whole document, so every accessor over it is null.
  `CosmosJson.GetJsonTextProperty`, and `GetHeldList` for a `RETURNING … ARRAY`, parse the fragment with the same
  function and let the refusal out, an `InvalidJsonException` naming neither the column nor the document. The fix is
  null in both. It leaves the accessors of other paths, and `WHERE JSON_QUERY(c."DOC", '$.long') IS NULL`, which drops
  the document: no row read shows the name (measured on 2026-12-25, on EN20261123 and EN20261202).
- **A backslash in a path's quoted name is read as written, where Calcite reads an escape** — *small, a wrong answer,
  and a document deleted that Calcite keeps; on `main`.* JsonPath unescapes a quoted name
  (`PathCompiler.readBracketPropertyToken`), so `'$["a\tb"]'` names the member spelled with a tab.
  `CosmosRexPaths.TryExtendByJsonPath` keeps the backslash and sends `c["a\\tb"]`, the member spelled with a backslash
  and a `t`; `'$["\\"]'` and `'$["\u00e9"]'` go wrong alike. So `DELETE FROM products AS c WHERE JSON_VALUE(c."DOC",
  '$["a\tb"].n') = 'x'` deletes the document holding `x` beneath the wrong member and leaves the one Calcite deletes
  (measured on 2026-12-25, on EN20261123 and EN20261202, under both targets). The fix is to unescape the name there as
  JsonPath does, which serves the path sent, the in-process type tests and an accessor over a constant document alike,
  and to escape it where the adapter spells a path to be read there: `JsonPathOf` in `CosmosPredicateLoader`, and
  `CosmosConstraint.AccessorOf`.
- **An in-process type test is false over a path the adapter does not read** — *small, a wrong answer, and a document
  deleted that holds the member; on `main`.* `CosmosFunctionBodies.Kind` parses its path with
  `CosmosRexPaths.TryExtendByJsonPath`, and takes a path that declines for an absent one. Calcite's accessors read more:
  a mode (`'lax $.v'`, `'strict $.v'`), a hyphen after a dot (`$.odd-name`), a quote in a quoted name, `[-1]`, a
  wildcard, a descent and a filter. Over each, `IS_DEFINED` is false beside a `JSON_VALUE` or `JSON_QUERY` that answers,
  and `DELETE FROM products AS c WHERE NOT IS_DEFINED(JSON_VALUE(c."DOC", 'lax $.v'))` deletes every document, where
  `'$.v'` deletes the ones that lack it (measured on 2026-12-25, on EN20261123 and EN20261202, under both targets).
  Appendix B.5 says the test asks the document what it holds at the path. The proper fix is the body reading such a path
  through JsonPath, as the accessor does; `CosmosTypeTestImplementor` refusing it, as it refuses an operand that names
  no path, is the stopgap, and fails the statement.
- **A projected `JSON_VALUE` of a whole number past int64 served as digits reads as its double** — *small, a wrong
  answer; measured on the emulators, and older than "fail like Calcite", whose checks found it.*
  `CosmosJson.GetNatural` reads a number `TryGetInt64` refuses as a `java.lang.Double`, so `GetText` renders the
  served digits `10000000000000000000` as `1.0E19`, and `9223372036854775808` as `9.223372036854776E18`, where Calcite
  in process reads the same digits through Jackson as a `BigInteger` and renders them as they are (measured in process
  on 2026-11-12; served with an exponent, `1E+19`, both read `1.0E19`). Both emulators return a whole double below 1e20
  as its digits, so `SELECT c."id", JSON_VALUE(c."DOC", '$.v')` over a stored `1e19` answers `1.0E19` there under
  either target's plan, as main does. Azure stores an integer written outside int64 as a double and prints it with an
  exponent, 2^63 as `9.223372036854776E+18` (`Service.IntegerOutsideLongIsStoredAsADouble`), which both read alike;
  that it prints no whole double in [2^63, 1e20) as digits is not pinned. The graphs hold the same of an `ANY`'s cast
  to text (`Calcite.CastOfARawValueToText`, `Sql/CosmosAxioms.cs`), so `SELECT c."id" FROM products AS c WHERE
  CAST(JSON_QUERY(c."DOC", '$.o' RETURNING ANY)['n'] AS VARCHAR) = '10000000000000000000'` is sent as `c.o.n = @p0`, a
  text no stored number equals, where Calcite renders those digits: a lost row. The fix is `GetNatural` boxing an
  integer outside int64 as a `java.math.BigInteger`, as Jackson does, and keeping `Double` for a fraction or an
  exponent, then restating `Calcite.CastOfARawValueToText` and holding the `VARIANT` and `ANY` readers and the
  `ORDER BY` comparison to Calcite over it.
- **An integer written in [2^63, 2^64) reads back two ways on the emulator** — *the emulator's alone,
  measured.* The emulator keeps such an integer as written and returns it so in a document read whole, but
  prints it projected as the double nearest it: 2^63 reads `9223372036854775808` through `SELECT VALUE c`,
  and through `c.v` `9223372036854775800` on EN20260907 and `9.223372036854776E+18`, as Azure prints it,
  from EN20261019. So a pushed projection answers another number than the plan that reads the document, and a
  comparison computed in process over two such projections, boxed in a `VARIANT` or not, answers another row:
  `JSON_VALUE(c."DOC", '$.tags' RETURNING VARCHAR) = JSON_VALUE(c."DOC", '$.more' RETURNING VARCHAR)` keeps
  `{"tags":9223372036854775808,"more":9223372036854775809}`, both columns reading back as the one double, where
  Calcite, comparing the two texts, drops it (measured on EN20261123 and EN20261202). `ARRAY_CONCAT`,
  `SETUNION` and `ARRAY_SLICE` print it so inside the arrays they compute, and `SETUNION`, `SETINTERSECT` and a
  comparison of two arrays compare it as its double, so under the emulator `ARRAY_CONCAT`, `ARRAY_UNION` and a
  comparison of two arrays are computed in process (`CosmosRexTranslator.RequireArraysAsStored`), a bridge until
  Stage 3's rows for them hold such integers, and `ARRAY_SLICE` and `ARRAY_INTERSECT` are computed in process under
  every target. No other integer printed two ways on EN20260907, where it was measured: 2^53 + 1, 2^63 - 1, -2^63 - 1
  and 2^64 each read back one way.
  Azure stores every integer written outside int64 as a double and prints it one way, whole or projected
  (`Service.IntegerOutsideLongIsStoredAsADouble`), so there the two plans agree (`reports/verify-bytes.md` §1). The
  `ORDER BY` yardstick's family *a double printed two ways* is exactly this now: it is named only where reading each
  printing as the double it stands for leaves the rows agreeing, the projected printing being the one the service
  answers when the yardstick asks it (`DESIGN.md`, *Differential testing*). It used to be named wherever a differing
  row held any number past 2^53, which could have hidden a real difference anywhere in [2^53, 2^63). Owed: what still
  gives EN20260907's printing alone — chapters 9 and 22, `DESIGN.md`'s *Reading a value back*, the statement of
  `Service.IntegerOutsideLongIsStoredAsADouble` and `CosmosServiceOrder`'s remarks, and in the tests
  `ServiceOrderModel`'s emulator printer, which `CosmosServiceOrderModelTests` and `CosmosKeyComparerTests` hold to it,
  and remarks in `CosmosStoredValueMeasurementTests` and `CosmosDeclaredFactPlanningTests`.

  The adapter's own wrong value beside it is fixed: `RETURNING BIGINT` over Azure's
  `9.223372036854776E+18` answered `9223372036854775807`, `CosmosJson.GetInteger` letting the double 2^63
  past a bound that was 2^63 itself and then saturating. It refuses now, as Calcite does in process.
  EN20260907's `9223372036854775800` is valid int64 text, which no reader can tell from a stored integer;
  that one stays the emulator's.
- **Whether a reading can refuse is asked by its type alone** — *small; it decides how often a filter in
  process reads whole documents.* A typed reading that can refuse a value (`CosmosJson.CanRefuse`: an
  integral width, a date or time, a UUID, GeoJSON, base64) is no longer moved beneath a filter that stays in
  process, nor carried beneath one for the filter (`CosmosProjectResidualRule.CollectPaths`), nor selected beneath one
  under a weakening the split pushes over a view's projection where the transpose would carry the filter beneath it
  instead (`CosmosFilterSplitRule.ReadsWhatCanRefuse`), since there it was read for rows the filter drops, or for rows
  that never reach the branch reading it, and failed the statement where Calcite answers.
  The ORDER BY yardstick found it on CI's linux-x64 emulator, which prints a stored 2^63 as Azure does
  (`DESIGN.md`, *A residual filter was the same wall*). Such a statement reads whole documents now, as it
  did before #210. A path the schema declares an integer within the width's bounds cannot be refused, and
  could move. That is a fact about documents, so the question belongs to the theory rather than to a
  second list in C#. `CanRefuse` answers for the guarded reading, but a traversal's element is selected
  bare, so one of a collection type refuses what is no array, as a `VARCHAR` one refuses a number. No plan
  is known to move such a reading beneath a filter, and the theory's answer must tell the two apart. A path
  the filter reads for every row it tests could be carried, as it was before #272, since it is then read for
  the rows Calcite reads it for; telling it from one read under a branch Calcite may not take waits on value
  positions in the IR (the entry below).
- **A refusing reading under a branch Calcite does not take** — *small, a failure where Calcite answers; found beside
  the fix above, and not yet fixed.* `CosmosProjectSplitRule` pushes the sub-expressions of a projection it cannot push
  whole, and each is read for every row the service sends. Calcite computes a `CASE` branch only where its condition
  holds, so `CASE WHEN LOWER(JSON_VALUE(c."DOC", '$.e')) = 'x' THEN JSON_VALUE(c."DOC", '$.w' RETURNING BIGINT) END`
  sends `(IS_NUMBER(c.w) ? c.w : null)` as a column, planned on 2026-10-20, and a 1E+19 at `w` would fail the statement
  where the condition is false and Calcite answers null. `COALESCE`'s later operands are the same question; an `AND` or
  `OR` is not, Calcite evaluating both operands (`Calcite.ConnectivesAreKleene`). So is a call the service fails over: a
  remainder beneath `CASE WHEN m <> 0` over a stored zero, whose column is no number, and `SQRT(n)` beneath `CASE WHEN
  n >= 0`, each a 400 on the emulator. Two more shapes compute such a call for rows Calcite does not: `MAX(CASE WHEN n >=
  0 THEN SQRT(n) END)`, which Calcite plans as `MAX(SQRT(n)) FILTER (WHERE n >= 0)`, as it does an aggregate over a
  `CASE` with no other arm, so the call is sent bare; and `SELECT SQRT(n) … WHERE INITCAP(g) = 'A'`, whose projection is
  sent beneath a filter kept in process and computed for the rows the filter drops. A `CASE` the service is sent whole
  guards its arms on both emulators (`CosmosDifferentialTests.AnOperatorOfASharedNameOrKindAnswersAsItself` asks one),
  and Azure's is owed a measurement. The fix is the one above: such a fragment, where a branch guards it and its reading
  can refuse, is not pushed. The rendering graph's switch (Stage 2) neither fixes nor worsens it: it writes `WHERE`
  conjuncts alone, `NoProjectionReachesS` holds that it is never asked of a projected expression, and the loader reads
  `CASE` as opaque. Stage 3 owns it: once value positions are in the IR, a branch's fragment is read beneath its
  condition and failure-free off it, with the set-aside cells the strata use, and nothing added in C#; its gates are the
  statement and a document in the differential, recorded as a divergence the day value positions open, source A sampling
  a branch's false condition beside a refusing reading, and C6 running projections.
- **A traversal's element of a `VARIANT ARRAY` compared with a value cast to `VARIANT` is sent as the service's
  equality** — *small, soundness; on `main`.* `SELECT JSON_VALUE(c."DOC", '$.id') AS "i" FROM items AS c,
  UNNEST(JSON_QUERY(c."DOC", '$.tags' RETURNING VARIANT ARRAY)) AS u(t) WHERE u.t = CAST('30' AS VARIANT)` sends `…
  JOIN t0 IN c.tags WHERE (t0 = @p0)`, `@p0` being `"30"`, and keeps `{"tags":["30"]}`, which Calcite drops: it holds
  the element in no `VARIANT` box, and so equal to no value cast to `VARIANT`. `u.t = CAST(30 AS VARIANT)` keeps
  `{"tags":[30]}`, which Calcite drops too, and `u.t <> CAST('30' AS VARIANT)` drops `{"tags":["30"]}`, which Calcite
  keeps, as `u.t <> CAST(30 AS VARIANT)` drops `{"tags":[30]}`. `WriteCast` writes a cast to `VARIANT` as the value
  beneath it, which is right beside a promoted column, whose value Calcite holds in a box, and wrong beside an element
  it holds in none. An item of the array compared so, `JSON_QUERY(…)[1] = CAST('30' AS VARIANT)`, is computed in
  process and answers as Calcite. The proper fix is the comparison's: where one side is an element held in no box and
  the other a value cast to `VARIANT`, it is not the service's equality, and is computed in process.
- **A selected `VARIANT` box of a typed accessor answers where Calcite fails** — *small, soundness; on `main`.* Over a
  stored value Calcite's own `JSON_VALUE … RETURNING` reads as another Java type than its type's — a whole number for
  `DOUBLE` or `BIGINT`, a fraction for `BIGINT`, a boolean or a text for `INTEGER`, a number or a text for `BOOLEAN` —
  Calcite's own plan fails reading the box (*Unable to cast object*), where the adapter answers. It reads the accessor
  at the service as its type, or as null over another, and Calcite boxes that; a `BOOLEAN`'s or a `BIGINT`'s box is
  written as the value beneath it and read back by its JSON kind, so `CAST(JSON_VALUE(c."DOC", '$.tags' RETURNING
  BIGINT) AS VARIANT)` selected over `{"tags":1.5}` reads back a `DOUBLE`. Measured under both targets beside
  Calcite's own plan over six documents alone, on EN20261123 and EN20261202, and again over the service's model once
  the other boxes were made in process. A constant's box, a number's box beside an array's and a box of a text are
  made in process (`CosmosJson.ReadsBackInItsOwnBox`, `CosmosPlannerTests.ABoxOverATextIsMadeOverTheText`) and answer
  as Calcite's, but over 2^63, whose text is the double the service holds (Chapter 7). The proper fix is the typed
  accessor's: a stored value of another type read as Calcite reads it, or the box made in process over a value the
  service does not hold as its type.
- **A constant accessor's number is bound as a double** — *small, soundness; on `main`.* `JSON_VALUE('{"v":1.0}',
  '$.v')` is sent as a parameter holding 1, which the service hands back as the number 1, and fails *Expected a JSON
  string, got Number* where Calcite answers `'1.0'`; `JSON_VALUE('{"v":9007199254740993}', '$.v' RETURNING BIGINT)`
  answers 9007199254740992 where Calcite answers 9007199254740993; and a `COALESCE` of a column with either answers
  alike. The cause is `CosmosRexTranslator.Plain`, whose conditional over a number is typed `double`, beside the
  service, which hands a whole number back as its digits. The proper fix is the one a collection constant has: a scalar
  constant whose binding would not read back as Calcite holds it is computed in process.
- **A typed array's `COALESCE` answers where Calcite's cast fails** — *small; on `main` over `DOUBLE` and `INTEGER`
  arrays, and now over every element type.* `COALESCE(JSON_QUERY(c."DOC", '$.tags' RETURNING VARCHAR ARRAY),
  JSON_QUERY('[]', '$' RETURNING VARCHAR ARRAY))` over `[30]`: Calcite's own plan casts the list its `JSON_QUERY` answers
  to the `COALESCE`'s type and raises `InvalidCastException`, `Integer` to `String`. The adapter's plan converts nothing,
  whether it sends the `COALESCE`, the cast rendered as nothing, or computes it over the pushed column, so the reader
  answers `["30"]`. A number array answers the reader's conversion too, the one Calcite's own plain column gives: a
  `BIGINT ARRAY` reads `[9223372036854775808]` as -9223372036854775808, `[18446744073709551615]` as -1 and `[1e20]` as
  9223372036854775807. Where only some documents hold such an element, that is a refinement; where a declaration puts
  one in every document, Calcite fails every row and the adapter answers. Why Calcite's cast converts over its own
  `JSON_QUERY`'s list and not over the adapter's column is not yet known.
- **`MEMBER OF` a typed collection is sent as `ARRAY_CONTAINS`, which equates what Calcite tells apart** — *small,
  soundness; older than the held reading, which does not change it.* `SELECT JSON_VALUE(c."DOC", '$.id') FROM items AS c
  WHERE CAST(1 AS BIGINT) MEMBER OF JSON_QUERY(c."DOC", '$.tags' RETURNING BIGINT MULTISET)` sends `WHERE
  ARRAY_CONTAINS(c.tags, @p0)` and keeps `{"tags":[1]}`, which Calcite drops: its `MEMBER OF` compares the needle, a
  `Long`, with the element it holds, an `Integer`, by Java's `equals`. A `DOUBLE` needle keeps `[1]` and `[1.0]` alike,
  and 9.223372036854775808E18 keeps `[9223372036854775808]`, which Calcite holds as a `BigInteger`; `NOT (… MEMBER OF
  …)` drops what Calcite keeps, a projected `MEMBER OF` answers true where Calcite answers false, and a null needle
  drops `[1,"x",null]`, which Calcite keeps. Measured under both targets' plans on EN20261123. The proper fix is the
  operator's: `MEMBER OF` is sent only where the needle cannot be null and is of the Java class Calcite holds every
  element the array may hold in.
- **An item of the partition key's column is read back in a `VARIANT` box** — *small, soundness; on `main`.*
  `c."$.category"['a']` addresses the path `c.category.a`, and the reader returns a selected column of it in a `VARIANT`
  box where Calcite's `ITEM` over the key's column holds the member in none. So `SELECT c."id", c."$.category"['a'] AS
  "e" FROM products AS c WHERE c."$.category"['a'] = CAST('bikes' AS VARIANT) OR
  INITCAP(JSON_VALUE(c."DOC", '$.name')) = 'Steel'`, which selects the item beneath the condition kept in process, keeps
  `{"name":5,"category":{"a":"bikes"}}`, which Calcite drops, bare, as a host plans and through the connection, on both
  targets; selected alone, the item reads `"bikes"` in a box where Calcite's reads `'bikes'`. The proper fix is the
  read-back's: read a `VARIANT` member selected through its path unboxed, as Calcite's `ITEM` holds it, or
  refuse that column until a row measures how Calcite's value reads back.
- **A number's box selected is made in process unless the number is a `BIGINT`** — *small; RU, never rows.* The
  reader boxes by JSON kind, a whole number as a `BIGINT` and a fraction as a `DOUBLE` (`CosmosJson.GetVariant`), where
  Calcite's box holds the type it boxed, so a selected box of a number of any other type is refused
  (`CosmosJson.ReadsBackInItsOwnBox`) and computed over the documents read. The proper fix is the reader's: box a
  selected number in its own type.
- **A selected `DECIMAL` of a scale is made in process** — *small; RU, never rows.* The service sends `7.50` back as
  `7.5`, and the reader keeps the digits it reads (`CosmosJson.GetDecimal`), so a projection typed `DECIMAL(p, s)` with
  `s` above 0 is refused (`CosmosJson.ReadsBackAtItsScale`) and computed over the documents read. The proper fix is the
  reader's: set such a column's scale from its type, though not a `JSON_VALUE … RETURNING DECIMAL`'s, which Calcite
  returns at the stored number's own digits (`DESIGN.md`, *The document column*).

---

## 8. Provider and integration

- **Connection options as operands** — *small.* Consistency level, preferred regions, application name,
  for callers who do not want to write a factory.
- **Lazy subschemas** — *small.* Container *definitions* are read eagerly when an account-level schema
  is built, so an account with many databases pays a read per container to reach one. Statistics are
  already lazy; the definitions want a lazy `Map`.
- **Client disposal** — *small.* See *A rebuilt root leaks its client* in section 1.
- **Opening a connection can stall while the machine is loaded** — *calcite-dotnet's, small.* The first
  connection of a connection string builds its root under a lock that the provider's pruning tick takes
  too (`CalciteDataSource.TryPrune`), every ten seconds by default, so each tick holds a thread of .NET's
  pool until the root is built, and the build needs one: `CosmosSchemaFactory.ReadContainers` blocks on
  a request. .NET adds threads slowly to a busy machine's pool and gives them to the ticks first, so
  `Open` may not return while the load lasts. Met at 100% CPU, with 63 ticks waiting on one connection's
  lock; with the pool held to eight threads, a tick a second and a reply fourteen seconds late, `Open`
  does not return either. The fix is a tick that passes over a data source whose root is being built.
- **Server-side functions** — *medium.* Cosmos has stored procedures and JavaScript UDFs. A UDF is
  nameable in a query, so it could be exposed as a Calcite operator the way the built-ins are.
- **The build follows Calcite's newest snapshot** — *small here; what blocks it is upstream.* The
  `Apache.Calcite.*` packages declare `calcite-core` 1.43.0-SNAPSHOT, which outranks the 1.42.0 the
  adapter names, so CI, which starts every run with no Maven cache, resolves whichever snapshot
  Apache published last, and a local build follows after a clean, up to a day late (appendix E.4),
  while the packages were compiled against the one that was newest when they were made. A snapshot
  that changes a signature they call fails plans at run time: CALCITE-7608 replaced the `Uncollect`
  constructor 2.0.1-pre.267 called. That also breaks an adapter already published, which keeps the
  packages it was packed with, for anyone who restores it afresh until a release made against the new
  snapshot goes out. A pin from here cannot hold: Apache keeps a superseded snapshot only a few days,
  and a pin made here would land in the adapter's own POM and name a build its users cannot download.
  The build becomes reproducible when the packages name the exact snapshot they were compiled against
  and that build is kept somewhere that serves it (calcite-dotnet's to do), or when Calcite 1.43.0
  reaches central, which is when the `apache-snapshots` repository leaves `Directory.Build.props`.
  The workflow has no schedule, so until then a breaking snapshot shows up on whichever run comes
  next, often an unrelated pull request; a scheduled run on `main` would show it there first. A
  snapshot can also move plans or answers the tests pin, as build 427 did by merging a traversal in
  Calcite's decorrelation and build 435 by letting that traversal's row of seven fields be read; a
  local build still resolving an older snapshot then fails those pins until it cleans. And the build
  converts the local repository's one `-SNAPSHOT.jar` copy, which a build rewrites from what it
  resolves, so one sharing that repository with a build still resolving an older snapshot can convert
  the older though it resolves the newer: the converted `calcite.core.dll` shows which was converted.

---

## 9. Observability

- **`CosmosDiagnostics`** — *small.* The one signal not surfaced: a large JSON blob per response, so
  it wants a switch of its own rather than to ride on the `cosmos.query` span.
- **RU regression tracking** — *medium.* The charge is on the histogram; assert that a query shape
  does not get more expensive.

---

## 10. Testing

- **A real account in CI** — *medium.* The emulator accepts statements Azure rejects and rejects
  features Azure implements; both have been found by hand. A nightly job against a real account is
  what stops the next one being found by a user — and it is where `CosmosDifferentialTests` and the
  routing measurement rerun their evidence against the real service.
- **Growing the differential corpus** — *small, forever.* The harness is done (`DESIGN.md` under
  *Differential testing*); every new pushdown should bring its statements to the corpus, and every
  translator addition is a candidate. Probed and in: filters, sorts, the aggregate forms, `LIKE`,
  and the array traversal — the guess that the oracle could not evaluate an in-process unnest was
  wrong, and the corpus says so.
- **No soundness check plans a statement through a connection** — *small, a gap.* The differential's
  parameterised half (`CosmosDifferentialTests.Run`), `RenderingInputs` and `RenderingCheckRun` plan
  through the harness, the adapter's rules and Calcite's `Calc` rules alone, and so do the pins in
  `CosmosParameterSwitchPlanningTests`. A connection's planner runs Calcite's standard rules too,
  which hand the adapter conditions the harness never builds: `IS [NOT] DISTINCT FROM ?` rewritten
  into a condition holding the parameter's own null test (*A conjunct the translator keeps still
  sends what the rendering graph declines elsewhere*), an equality's value substituted, a `HAVING`
  on a group key moved beneath the aggregate, an `IN` list past 20 turned into a semi-join. Over
  3,744 connection cases on each emulator #276's last review found nothing else outside a recorded
  class. The fix is a connection leg for the parameterised half: each statement run through a
  `CalciteDataSource` over the corpus's containers, the oracle the same connection with the pushdown
  rules excluded through `Hook.PLANNER`.
- **Emulator gaps, asserted — done for the two that were wrong; keep the shape.** A skip must be
  earned by detecting the gap, never by asking which endpoint answered: the flat request charge and
  the discarded composite index were both hard-coded to `IsEmulator`, so an emulator that fixed
  either would have gone on skipping for ever. Both now measure the gap and report it, and the
  index-metrics pair already did. Any future gap belongs in that shape. *(Retained here as the rule
  rather than as a task.)*
- **The axiom registry is not read by the translator** — *small.* Every `Service.` row of
  `Sql/CosmosAxioms.cs` that was measured on the emulator alone is now measured on the probe account
  too, and the order's own rows — code point order, the constants, the excluded path, the composite
  index, the rank's direction, the merge across partitions — are pinned by tests that skip where the
  account in hand cannot show them. The rendering graph reads a row's outcomes (`CosmosAxiomRows`); the
  translator still encodes each fact where it uses it, and reading the registry, refusing where a row
  names only one target, is the step after.
- **Ternary logic partitioning passes over the fixes** — *done; what it found is kept below.*
  `EveryPredicatePartitionsTheRows` (`DESIGN.md`, *Differential testing*) fails on main: 131 of
  1,000 predicates. Over the fixes for A to K it failed two, both L, and with L closed the gate's
  1,000 pass. Whatever fails from here is a defect, a fix missing a shape or a cause nobody has
  named. Besides A to K it found two causes, each a wrong answer from ordinary SQL:
  - **L: the presence weakening read a `CASE`, or a disjunction, as needing every path it reads** —
    *fixed.* A `CASE` now observes absence, and `CollectPaths` takes only what every branch of a
    disjunction needs, or every operand of a compound read as a value (`DESIGN.md`, *A position
    belongs to a predicate*). The disjunction half was the last to fail over the fixes: two of the
    1,000 predicates, each a `NOT φ` the converter had turned into a disjunction with a negated
    compound for a branch. Those two and both witnesses below are in the differential corpus.
    - `SELECT c."id" FROM typed AS c WHERE CASE WHEN CAST(JSON_VALUE(c."DOC", '$.price') AS DOUBLE)
      > 8E0 THEN c."$.category" = 'b' ELSE c."$.category" = 'a' END` should keep 4 and 5. It kept
      5, having sent `WHERE (IS_DEFINED(c.price) AND IS_DEFINED(c.category))`. Document 4 has no
      price.
    - `SELECT c."id" FROM products AS c WHERE NOT ((JSON_VALUE(c."DOC", '$.price') <> 'SPRINT' AND
      JSON_VALUE(c."DOC", '$.price' RETURNING INTEGER) < 10) AND (c."$.category" IN ('Sprint!',
      'none') OR (CAST(JSON_VALUE(c."DOC", '$.price') AS DOUBLE) * 3E0) = 100E0))` should keep 1,
      2, 3 and 7. It kept 1, 2 and 3, having sent `WHERE (IS_DEFINED(c.category) AND
      IS_DEFINED(c.price))`. Document 7 has no category.
  - **M: the null guard over a `COALESCE` named the paths inside it** — *fixed, by the guard
    declining over an operand that observes absence (`DESIGN.md`, *A position belongs to a
    predicate*).* `<>` was pushed as `IS_DEFINED(p) AND NOT IS_NULL(p) AND (… != @p1)`, and a
    negated comparison gained `OR IS_NULL(p) OR NOT IS_DEFINED(p)`, both over the path the operand
    reads. Where the operand is `COALESCE(JSON_VALUE(…), 'none')` it is never null, so the guard
    dropped every document without the path. Rechecked over the fixes: none of the 1,000 predicates
    fails for it, the three witnesses agree, and so do seven neighbours, a typed accessor, the
    promoted column, a fold, a `NULLIF`, a coalesce of two paths, a `CASE` under a `NOT` and an
    ordering. All ten are in the differential corpus.
    - `SELECT c."id" FROM typed AS c WHERE COALESCE(JSON_VALUE(c."DOC", '$.big'), 'none') <>
      'bikes'` should keep all nine documents, and kept 9.
    - `SELECT c."id" FROM products AS c WHERE COALESCE(JSON_VALUE(c."DOC", '$.category'), 'none')
      <> 'bikes'` should keep 3 to 7, and kept 3 to 5.
    - `SELECT c."id" FROM products AS c WHERE NOT (COALESCE(JSON_VALUE(c."DOC", '$.tags[0]'),
      'none') = 'outdoor')` should keep 2 to 7, and kept nothing.

  And F was wider than the case folds. `SELECT c."id" FROM products AS c WHERE
  COALESCE(JSON_VALUE(c."DOC", '$.price'), 'none') = '120'` should keep 1, and kept nothing: the
  `COALESCE` was compared as the raw number, the rendering test reaching only the comparison's
  direct operands. Over the fixes it agrees, and it is in the corpus.

  Review found one more of L's kind that partitioning could not: the weakening read through every
  function as though each were null for a null, and `CONCAT_WS`, `ARRAY[…]` and `ARRAY_CONTAINS`
  over one are not — *fixed* (`DESIGN.md`, *A position belongs to a predicate*), and the four
  statements that lost rows are in the corpus.
- **The `ORDER BY` yardstick** — *built, and a default run of the class; two things owed.*
  `EveryOrderIsOneCalciteAllows` and `CosmosServiceOrderModelTests` (`DESIGN.md`, *Differential testing*)
  judge every order the service computes by what Calcite allows. Over main both failed, in the families
  expected: text across U+D800, undefined and null on a leading key, 2^63 read back, and `_etag`, which
  Azure refuses to order by. Since the anchored read neither fails, the floors (`PushedFloors`) hold what
  each container pushes, and the model asks the one place by default. Two families of wrong answer that
  are no order's, both the emulator's, are reported apart where the statement sent no order (`Findings`):
  `INDEX_OF` counting code points (section 4; `CHAR_LENGTH` pushed as `LENGTH` was here, and no longer pushes
  over text of any character) and the integer in [2^63, 2^64) printed two ways (section 7). Owed:
  - **The merge, on Azure.** `CosmosOrderMergeMeasurementTests` has not run, no container with two
    physical partitions existing now; it runs against one the caller names (appendix E), and runs the
    reader itself over the merge beside measuring it.
  - **A page sent with no order is judged as one done in process.** `OrderJudgement.Pushed` looks only for
    an `ORDER BY` or an extreme in what was sent, so a plan sending `OFFSET n LIMIT m` alone, a page, counts
    as in process, and a window of the wrong rows the service chose there is called the CLR runtime's own, a
    subquery's page always and another wherever the same statement unpaged holds the right rows, or a finding
    of its own where the same statement unpaged is that finding.
    The gate's three pages are windows of tied rows, a `WHERE` pinning the key, so nothing is hidden today;
    the rule should count a page sent as pushed.

  The CLR runtime's own misorders are reported apart and are not the adapter's: about 117 or 118 of the
  gate's statements at the tip (94 on main), every one a sort of two keys or more done in process,
  multi-key text by culture, the count varying with the order the service returns ties in. The fix is
  `calcite-dotnet`'s: `JavaComparisons.Compare` should compare a string ordinally and route NaN through
  `Double.compare`.

  The same comparator misjoins. The runtime's merge join over text keys sorts its inputs ordinally and
  compares their keys by culture, so it misses a match where the two orders part, `A` beside `a`, and
  `NOT EXISTS` and `NOT IN` answer wrongly wherever Volcano takes one: in Calcite's own plans, the
  differential's reference among them, and in the adapter's, on `main` alike. Over four documents of
  `products` whose `k` are `a`, `A`, `b` and `a`, the first and third holding `s` of `q`, `SELECT c."id"
  FROM products AS c WHERE NOT EXISTS (SELECT 1 FROM products AS d WHERE JSON_VALUE(d."DOC", '$.k') =
  JSON_VALUE(c."DOC", '$.k') AND JSON_VALUE(d."DOC", '$.s') = 'q')` answers the second, first and fourth
  where SQL answers the second, a one-key sort of `k` ordering `A`, `a`, `a`, `b` and a two-key sort
  `a`, `a`, `A`, `b`. It is the runtime's to fix, by the same `JavaComparisons.Compare`.
- **The partition generator's vocabulary** — *small.* Its text expressions are an accessor, a
  column or a cast under `UPPER`, `LOWER`, `COALESCE` or `||`, and every one of those but the
  `COALESCE` is null for a null — which is why the run never met a function that answers a value
  over one, and review did. Drawing `CONCAT_WS`, a constructor read through `CARDINALITY` or an
  element, and a library function or two would let it ask the question the strictness rows answer
  (`CosmosStrictness`; J's `IsNullWhereAnOperandIs` until g18). Each costs Calcite's evaluation of it in
  every statement that draws it.
- **Where the gate's partition run belongs** — *small, and the owner's call.* Every run of the
  differential class judges the first 200 predicates, in three to five minutes; the gate's 1,000
  run only where `COSMOS_PARTITION_GATE=1`, in sixteen to twenty-one, and nothing sets it yet. The
  full run belongs in a nightly job or in a gate before merging, a change to the translator or the
  split rule above all, and which of the two is the owner's to decide. The default being its
  prefix, either is the pull request's run carried further, and the variable is how it asks. The
  rendering check reuses it (decision D6), and its 1,000 run before each of Stage 1's pull requests.
- **What the partition run costs** — *medium.* Most of it is Calcite compiling the reduction of a
  literal's cast with Janino, under IKVM, in statements the adapter plans. A host planning through a
  connection pays the same, which makes it worth reducing for its own sake, and the cheaper it is the
  more of the 1,000 a pull request can afford.
- **A malformed response's failure mode** — *small.* A lookup-join stub returning raw documents
  instead of the statement's projection once produced a null reference inside the join's result
  selector, and which access produced it was never established. Worth knowing whether a malformed
  service response fails loudly or quietly.
- **The raw reading leaves out raises Calcite was measured to make** — *medium, and it touches plans.* A `VARCHAR`
  column's reader fails over anything but a string, as a `CHAR` column's does
  (`Calcite.ACharColumnComparesTheStringItHolds`), an ordering over a `VARIANT` fails to compile, and `ANY` raises on an
  ordering across types (`Calcite.RawNullIsSqlNull`). `PredicateAtom`'s raw reading answers there without `Raises`,
  which `NeverTrue` and `AlwaysFalse` read as leave to decide. `id` and `_etag` hold strings, so the first needs a field
  typed `VARCHAR` or `CHAR` and read as stored: a `CHAR(5)` field's `<> 'a'` is sent as its presence, its null test and
  `c.v != "a    "`, which keeps a stored number over which Calcite fails the statement; an item of a `JSON_QUERY …
  RETURNING ANY` reaches the third, measured on `main` too: `JSON_QUERY(c."DOC", '$.o' RETURNING ANY)['n'] > 'a'` is
  sent as `c.o.n > @p0` and drops a stored number, where Calcite raises. Whether a plan reaches the second is unchecked.
  `IrEval` reads them through a named column alone, and unnamed stays inside the table, so population D does not yet
  hold the table to them. Adding `Raises` changes verdicts. The rendering graph's raw cells read them since g10, the
  raise alone across types, outside the coarse answer, and the reduce's raise question reads those cells since
  2026-11-10 (`PredicateAtom.RaisesOver`); the verdicts still read the coarse answer.
- **The facts graph reads a raw number by its value, where an `ANY` reads one by its box** — *small, and it touches
  plans.* An `ANY` holds a number not written as a long as its double (`Calcite.RawNullIsSqlNull`), so a stored
  `29.9999999999999999` is equal to 30 and `9007199254740993.0` below 2^53 + 1. The coarse raw equality says no number of
  another value equals the literal, so `NeverTrue` may decide it over a path whose numbers round onto the literal; the
  `readsexactly` rows call raw beside a number coarse, so no stratum rests on it. S's cells read the box (g10). `Kept`
  keeps the literal's rounding window since 2026-11-10, so what an assumption establishes loses no such number; the
  verdicts still read the value.
- **An integer reading compared with a fraction raises once its digits pass what the fraction's scale leaves** —
  *small.* Calcite compares an `INTEGER` or `BIGINT` reading with a fraction literal of scale s by casting the reading
  to `DECIMAL(19, s)`, and raises `Value N cannot be represented as a DECIMAL(19, s)` once the integer's whole digits
  number more than 19 − s: the typed column, `RETURNING` and the text's casts alike. So an `INTEGER` reading compared
  with `6.0000000000000001` (scale 16) answers over a stored 999 and raises over 1000, a `BIGINT` one compared with
  `2.5` raises over 10^18 and -2^63, and with `42.5` over 2^63 − 1, where it compares 2^53 + 1. Both graphs' cells
  answer TRUE or FALSE alone over all of these but the last, which they answer with the raise; a `SMALLINT` or `TINYINT`
  column raises the same way, and its cells already answer the raise, since its `RETURNING` raises over every number.
  `Calcite.ColumnReadsWholeNumbersAsItsType` states it of the column and measures it over a `TINYINT` (127 beside
  0.10000000149011612), but no mode states it and neither mode of `IrEval` models it, so nothing either is held to
  reaches it; a mode on that row, its measurement widened to `RETURNING` and the text's casts, read by the typed
  orderings over number cells, would.
- **The text's cast to `DOUBLE` reads a signed `NaN`, which Calcite's parse refuses** — *small; older than the
  evaluators' modes.* `Renderings.ParseDouble` takes a sign before `NaN` as it does before `Infinity`, where Java's
  parse takes one before `Infinity` alone: in process `CAST('+NaN' AS DOUBLE)` raises `NumberFormatException`, while
  `'+Infinity'` and `'-Infinity'` parse. So over a stored `"+NaN"` or `"-NaN"`, a space before it or a tab after it
  included, every comparison of the cast answers TRUE or FALSE in both graphs where Calcite raises; `"NaN"` and `" NaN"`
  read as NaN in both, and `"nan"` raises in both. The proper fix is a mode the parse's row states, once its measurement
  holds a signed `NaN`; no row may say so before.
- **A `REAL` compared with a literal spelled approximately reads the stored spelling** — *small, soundness; older than
  the evaluators' modes.* A `REAL` literal no decimal holds, such as `CAST(1.0E30 AS REAL)`, is spelled approximately
  (`~1.0000000150474662E+30`), and the typed reading places a number against a `REAL`'s floats only beside an exact
  literal (`Typed.Number`). Beside this one it falls to the coarse comparison on the point, which reads the stored
  number's spelling rather than the float the column reads, so a stored 1E30 answers FALSE or a raise in both graphs
  where Calcite's column, its float being the literal, answers TRUE. The raise is `RETURNING REAL`'s, which raises over
  every number; the column's TRUE is missing. A `DOUBLE` literal beside a `REAL` column comes with Calcite's cast of the
  column to `DOUBLE`, which the loader leaves opaque, so only a `REAL` literal reaches it (read from the code). The cell
  check finds the same of `~1.7976931348623157E+308` over a stored 1.7976931348623157E+308, an atom no `REAL` literal
  spells, now that `IrEval` widens a `REAL` beside an approximate literal to a double as Calcite does
  (`IrEvalCalciteTests.ARealColumnBesideAnApproximateLiteralComparesAsCalciteWidensIt`). The fix places an approximate
  literal through the `REAL`'s float as an exact one is placed, which changes what a cell answers.
- **A `VARIANT`'s numeric equality is exact in type** — *small; RU, and rows in a condition kept whole; on `main`.*
  `"$.pk" = CAST(42 AS VARIANT)` is false of a stored 42 in process, which reads it as a `BIGINT`; the service keeps it.
  The translator does not write it as `c.pk = 42` where the conjunct is its own: in a filter it is computed in process
  with at most the path's presence sent, but in a condition the older writer keeps whole it is sent, and keeps the
  documents Calcite drops (*A conjunct the translator keeps still sends what the rendering graph declines elsewhere*).
  Selected, the box is made in process (`CosmosJson.ReadsBackInItsOwnBox`). A computed number in a box is compared in
  process too, beneath a cast that converts nothing or in an arm of a `CASE` of boxes, a numeric `CASE`, `COALESCE` or
  `NULLIF` in a box being one itself (`CosmosRexTranslator.IsBoxOfAComputedNumber`):
  the loader reads no place in the box of a call, so the conjunct is opaque to the graph, and the older writer refuses
  it. Read as a place, the graph could send the path's presence.
- **A filter over `RETURNING VARIANT` runs in process** — *small; RU, never rows.* The loader reads `JSON_VALUE …
  RETURNING VARIANT` as a `RETURNING` of `VARIANT` (`typed:VARIANT`), whose value no row measures, so S proves nothing
  over it and Calcite evaluates every filter over it: a comparison, a null test and a type test. Calcite holds what it
  reads in no box: it equals no value cast to `VARIANT`, `=` false and `<>` true where the path holds a scalar and null
  where it holds none, and its null test is the path holding no scalar (`Calcite.VariantEqualsOnlyItsOwnBox`). No rule
  reads those cells; rows of its own would let S send the null test and the type tests. It addresses no path
  (`CosmosRexShapes.IsJsonAccessor`), so a select list holding it reads the document, and through a connection fails
  where the path holds a scalar, as Calcite's own does, its value in no `VARIANT` box; a row measuring how Calcite's
  value reads back would let it be sent as a guarded column. The audits of a reading ask it its null, presence and type
  tests and a parameter bound null, the only value the driver binds to a `VARIANT`; every atom over it may raise
  everywhere, no row reading it, so the raise audit asks nothing of it (`PredicateAtomRaiseTests.RaiseEverywhere`). In
  scratch alone it was seen that an ordering over it fails to compile and that `LIKE` over it fails at run time over
  every value, strings among them; rows of its own would measure both.
- **A filter over `RETURNING ANY` runs in process** — *small; RU, never rows.* The loader reads the `ANY` a statement
  writes as `typed:ANY`, which no row reads, so every atom over it keeps every value and may raise over every class
  (`LoaderReadings.Unchecked`), it addresses no path, and Calcite evaluates every filter over it, an item of it and an
  accessor over it. That costs request units: its `= 'x'` and `IN` read every document where they could be sent as
  `c.a = @p0`, its null test could be sent as `NOT IS_DEFINED(c.a) OR IS_NULL(c.a) OR IS_ARRAY(c.a) OR IS_OBJECT(c.a)`,
  and its `LIKE 'x%'`, `+ 1 > 5` and `ABS(…) > 1` send nothing of the path's presence. Rows of its own, measured as
  `CalciteItemMeasurementTests` already reads it (null over an absent path, a null and a structure, a scalar as itself),
  would bring each back, and paths read through it. The reader is shared with a computed place typed `ANY`, whose `ABS`
  raises over a string where the accessor's value would not, so the two readers part first.
- **The typed reading leaves out a column's raise over a structure** — *small, and it touches plans.* A field typed
  `BIGINT`, `INTEGER`, `DOUBLE` or `BOOLEAN` fails the statement over an object or an array (`CosmosJson.GetInteger`,
  `GetDouble`, `GetBoolean`), where `RETURNING` answers null, and `PredicateAtom`'s typed reading answers as
  `RETURNING` does, which `NeverTrue` reads as leave to decide. Read from the code and modelled in `IrEval`'s column
  mode; the column measurement holds no structure. The typed cells answer the raise, and the reduce's raise question
  reads them since 2026-11-10, so a reduce never rests on it; the verdicts still read the coarse reading.
- ~~**The typed reading compares numbers exactly, and says a fraction raises alone**~~ — *done, 2026-11-12.* A
  `DOUBLE` or `FLOAT` column and `RETURNING DOUBLE` compare the doubles they round to, correctly rounded, and an integer
  type's column reads a number not written as an integer as its double where that is whole within the type
  (`CosmosJson.GetInteger`); `On`, `Over` and the cells place a number so (`PredicateAtom.Typed.Number`), and since
  2026-11-10 `Kept` keeps the literal's rounding window and an integer type's column's whole-valued fractions. What
  raises is read as the service returns the number (`Typed.Raises`): `RETURNING DOUBLE` over every number that may come
  back as digits, `RETURNING INTEGER` and `BIGINT` nowhere they read every number as their column does.
- **A numeric cast of a raw value is each column's own, and the facts graph reads it as a truncation** — *done at
  h15b.* `CalciteVariantMeasurementTests.ACastOfARawNumberIsEachColumnsOwn`: an `ANY` converts the Java number the
  reader built, so `CAST(… AS INTEGER)` wraps a long beyond an int (4294967297 is 1) and holds a double at the limit; a
  `VARIANT` raises beyond the type and casts a string or a boolean to null; a `VARCHAR` column refuses a number.
  `NumberCast` read every one as truncating and saturating, so the split rule's window for `CAST(… AS INTEGER) = 1`
  dropped a stored 4294967297 an `ANY` reads as 1. Since h15b the shared cast rule reads a cast only where a row
  measured it (`measuredcast`: the text's parse as `INTEGER`, `BIGINT`, `DOUBLE` or `BOOLEAN`, and a raw value's cast
  to text), keyed by the reading it converts with its column apart, so a numeric cast of a raw value reads nothing in
  either graph and no window rests on it (`PredicateVocabularyTests.ACastIsAReadingWhereARowMeasuredIt`); the corpus's
  one such cast sent nothing before and after. A `Calcite.*` row stating each column's cast would make it a reading of
  its own.
- **The coarse cast to a double reads a decimal's double by .NET's cast** — *small, and it touches plans.*
  `Renderings.DoubleOf` casts, which rounds twice and misses at 9007199254740994.4: the coarse `CAST(… AS DOUBLE) =
  9007199254740994` answers FALSE of a stored 9007199254740994.4 where Calcite answers TRUE, and `Renderings.SameNumber`
  reads a raw value's number alike. `DoubleBound`, which the cells read, parses the invariant text, as spec §3.14 asks of
  the split; the facts graph reading it would change plans at such boundaries, and `CellAnswersStayInsideTheCoarseAnswer`
  allows the cast's cells the truth its coarse reading leaves out.
- **`RETURNING DECIMAL` compares a stored fraction through its double's rendering** — *small, and it touches plans.*
  Jackson reads a number not written as an integer as a double, and the clause parses the text Calcite renders it as:
  29.9999999999999982 reads as 30. `NumberCast.Holds` compares the value exactly, so the coarse reading answers FALSE
  where Calcite answers TRUE; the cells read the rendering.
- **The two numeric orders are evaluated as one** — *small, with a measurement for the next probe-account run.* `Service.IntegersOrderExactly` names each target's comparator apart since f345 (F3): `numeric` on Azure,
  `numericpointedasdouble` on the emulator, which holds a whole number written with a point as its double. Since G2
  each comparator's reading of a whole number within int64 is a `wholereads` row, by its value, its double or both,
  which the leaf places a cell by (DESIGN.md, *Answer roles, pairs and failure, S's (G2, G3, G4)*). Azure's row reads
  both, as the emulator's does, since the theory spells a whole number alike written with a point
  (`reports/verify-bytes.md`): a stopgap. Read as its value alone, S moved: under Production it wrote `v = A` past 2^53
  where the translator's Rex claims `Equal` of a typed `BIGINT`, which reads a number written with a point by its double
  (`RenderingRexBuilderTests.EveryPushedWeakeningRoundTrips` refused it), and under the emulator's set the generate
  simulation sent 375 differential conjuncts exactly, not 377. It goes when the witnesses below are measured and the
  builder writes such a comparison as S proves it, which waits on the measurement: the switch (h15) called no probe
  account, and S's rows read `wholereads` as they stood, so nothing it proves past 2^53 moved. The harness cannot tell the two
  apart: its order witnesses are integers, which both order alike, so the emulator's record reads `Numeric`, which
  `CosmosOutcomeHarness.Check` accepts as Azure's answer, and naming the pointed comparator there would make every
  integer witness answer two. Witnesses that do tell them apart, 2^54 + 1 beside 18014398509481986.0, which the
  emulator holds as 2^54 and Azure as itself, neither tying another witness, measured on both targets, let the harness
  name `NumericPointedAsDouble` and the emulator's record read it; added to the catalogue, they leave the record of
  2026-10-21 short of Azure's claim (`CosmosAxiomsTests`), so they wait on the probe account's run of
  `IntegersOrderExactly` over them. Since 3B it costs a `BIGINT` compared with a parameter over a path that may hold a
  number past 2^53, computed in process from the switch (24 of the census's pushes under Production): Calcite's side
  reads such a number both ways too, its column reading one written with a point by its double, so each target's own
  read-back (`Service.IntegralNumbersReadBackAsHeld`) is to be read on both sides; a cell of fractions past 2^53 against
  a parameter's integers stays unplaced even then (DESIGN.md, *A `BIGINT` against a parameter*).
- **A comparison with a null literal has no row** — *small.* `ServiceLeaf` keys `c.v = null` over a null as
  `Equal/Null/Null`, which no planned row holds, so it answers widest. The translator records that the service equates
  a JSON null with a null (`CosmosRexTranslator`, its equality of two values that may be null), with no registry row; one
  is owed if a written form carries a null literal.
- **A comparison of two constants, one of them null, is sent as the service reads it** — *small, rows Calcite drops.* In
  the host Chapter 21 describes, which folds no constant, `c."$.k" = 'a' AND NOT (NULL = 1)` sends `NOT (@p1 = @p2)`
  with a null and a 1, which the service answers true: a `DELETE` removes every document of `a`, one by one, where
  Calcite removes none. A connection folds it first. The fix reads a comparison with a null constant as unknown.
- **A `NOT IN` of a sub-query is read as null over an absent operand** — *small, rows Calcite keeps.* `IN` is among the
  functions `Calcite.ListedFunctionsAreNullOverANullOperand` lists (`Sql/CosmosAxioms.cs`), measured over literals
  alone, so where a planner leaves sub-queries to the cost-based search `label NOT IN (SELECT t.v FROM UNNEST(tags) AS
  t(v))` also sends `IS_DEFINED(label)`, and a document with neither `label` nor `tags` is lost, to a `SELECT` and to a
  `DELETE`: `NOT IN` of nothing is true. The fix reads a call holding a sub-query as strict in nothing.
- **A stratum resting on a coarse reading is not read beside a later round** — *small, and it touches plans.* A later
  round's conjunct is read beside the facts it was rendered from only where the facts graph reads every conjunct that
  stratum assumes as Calcite does (`DESIGN.md`); beside a typed number, `DECIMAL`, a double or a cast of a raw value the
  stratum may be wrong, and the translator relies on it: over a typed column, kind 5.0000000000000001 reads as 5 and a
  label the declaration leaves free beside it may be the number 7, which the bare `c.label = "7"` a later round writes
  drops (`AStratumAConjunctReadCoarselyRestsOnIsNotRead`). Since the switch S writes the family and states nothing
  beneath such a stratum (`CosmosStatementScope.StratumFor` gives the root), and since h15 an arm is stated beneath only
  what F's `Exactness` ruleset reads exactly of its conditions, so the label is sent as its text alternatives and its
  presence, the arm beneath `IS_NUMBER(label)` sending the number 7, and the bare `c.label = "7"` the stratum would
  license stays in process: a regression O2 lists, its reason *a stratum read at the root*. RU, never rows; the facts
  graph reading the cells (*F does not read the cell readings*, below) would give the push back. The wrong answer is
  met for the typed kind since 2026-11-10: `Kept` keeps the window a typed number may find equal, so a stratum assuming
  `kind = 5` keeps 5.0000000000000001 and the label beside it may be a number (`DESIGN.md`, *Which stratum a later
  round may rest on is a row*). The strata still rest only on the exactly-read rows, so the push is not back. The gate
  stays: G12's and G16b's planted runs, every condition read exactly, now keep the document too, so for this case the
  gate is redundant beside `Kept`, but retiring it gives the label's push back, a plan change to predict and digest on
  its own, beside an audit that `Kept` over-approximates every reading a stratum may rest on (*What a filter keeps rests
  on `Kept`*, below). The deletion and the lowering read the same relation (`CosmosStatementScope.Beside` and
  `ExactSiblings`), so the argument that retires the gate retires theirs too, which gives back the implied conjuncts
  they send beside a coarse sibling: 11 of the pull-request digests' 1,181 lines and 20 of the gate's 3,492.
- **A check that holds a conjunct it cannot judge is unproven** — *medium.* Nothing the service reads beside a checked
  conjunct is left out of its check, so a conjunct skipped as outside the IR makes every conjunct beside it unproven:
  94 per pull request after c13, most beside `IS_STRING`, a pattern or arithmetic the loader reads as opaque. The
  coverage line reads such a conjunct at its own position, which leaves the check's `AND` licence and range need unread
  there; bringing those terms into the IR is the fix.
- **A refutation over two paths composes no further** — *small.* A junction refuted through its sibling's identity sets
  two paths and has no `refutedat` row, so composing it again would need each path it sets to lie apart from the next
  sibling's; a refutation two junctions deep is unproven. The first family's wrong answers need one.
- **Only sibling properties are disjoint locations** — *small.* `$.a.b` and `$.c` lie apart in every document, but the
  `disjoint` rule derives it only for two properties of one parent, so a refutation across them is unproven.
- **The facts graph reads a text cast of a raw value as its rendering, and over a `VARIANT` it is null** — *medium, a
  wrong answer, and it touches plans.* Over a promoted path's `VARIANT` column Calcite casts every boolean and number to
  `NULL` and raises over a structure; an `ANY` renders them; a `VARCHAR` column reads a string alone
  (`Calcite.CastOfARawValueToText`). `PredicateAtom`'s coarse cast reading (`cast:VARCHAR:raw`, `Text` over structures)
  answers a boolean or a number as its rendering, and so does the translator (`CosmosRexShapes.IsDocumentValueType`:
  "Calcite's cast over either is the value's own rendering"). Over a present boolean the facts graph decides `NOT
  (CAST(raw(flag) AS VARCHAR) = 'x')` `Always` and `CAST(raw(flag) AS VARCHAR) IS NULL` `Never`, where Calcite answers
  `UNKNOWN` and `TRUE`, and `WHERE NOT (CAST("v" AS VARCHAR) = 'b')` keeps `"a"` alone in process where `NOT (c.v = "b")`
  keeps the booleans too. S reads the columns' union on its cells since g09 (`RawText`), a rule over the
  row's columns since h12 (`rawunion`), and `IrEval` reads the cast through a named column; F's reading, and the unnamed
  `IrEval` population D holds it to, want the same union. Narrowed on 2026-11-10: `Kept`'s part is done, the cast
  keeping by its column's answer (`rawunion`), so a null test over a `VARIANT`'s number no longer contradicts, and
  `CAST(c."$.category" AS VARCHAR) = '30'`, which S sends exact as `c.category = @p0`, now routes to `"30"`
  (`CosmosPlannerTests.ACastAgainstTextANumberRendersAsIsTakenOverAVariant`). What is left is the facts graph's reading
  of the cells: the coarse `On` and `Over` verdicts, so `NOT (CAST(raw(flag) AS VARCHAR) = 'x')` is still decided
  `Always`, and over a `VARIANT`'s number the cast's `IN` of two texts `AlwaysFalse` where Calcite answers
  `UNKNOWN` (population D's long run drew it once in 5,000, seed 20263941, and draws the cast through no named column
  since, as it draws the cast elsewhere: `Statements.Besides`, to name the column again with the fix); and the unnamed
  `IrEval`. It is on main, and left for a change of its own after "fail like Calcite": the fix goes with F's reading of
  the cells, which reads the union where the rendering is read.
- **`SAFE_CAST` of a raw value to text loads as the plain cast's reading** — *small, latent; older, main the same.* The
  loader reads `SAFE_CAST(c."$.category" AS VARCHAR)` as it reads the `CAST` (`CosmosPredicateLoader.Cast`'s branch for
  a text cast, which `CosmosRexShapes.TryTextCastValue` opens to both), so the null test of either loads to
  `(cast(VARCHAR, raw($["category"] VARIANT)) is null)`. That reading's `VARIANT` column raises over an object or an
  array (`Calcite.CastOfARawValueToText`), so its cell there reads a raise alone, in both graphs, where Calcite in
  process answers `SAFE_CAST`'s null test TRUE over either and raises on nothing. `Cast`'s own remarks say `SAFE_CAST`
  converts as no row measured, which its last branch keeps (`kind == CAST`) and its branch for a text cast does not. No
  wrong form came of it: the statements over it judged against Calcite in process on both targets found none, S keeping
  its null tests in process and its exact forms agreeing over the structures. The fix is the loader reading a
  `SAFE_CAST` of a raw value as no reading, as its last branch does, or a row measuring `SAFE_CAST`'s null where the
  cast raises and a reading named for it. `DESIGN.md`'s *Casts over document values* says the two differ only where a
  conversion fails, "which rendering a value as text never does", which the row contradicts for a `VARIANT`; it is
  corrected with the fix.
- **A projected or grouped type test over `JSON_VALUE` is written over the rendering** — *medium, a wrong answer; the
  column's, h37.* The translator writes a column's `IS_STRING(JSON_VALUE(DOC, '$.v'))`, and every type test and
  `IS_DEFINED` beside it, as the function over the value's rendering, `IS_STRING((IS_PRIMITIVE(c.v) ? c.v : null))`
  (`WriteNamedFunction`, the `DirectFunctions` spellings), where Calcite's body asks the document at the path
  (`CosmosTypeTestImplementor`). Over an absent path, an object or an array the rendering is null, so `IS_NULL`,
  `IS_DEFINED` and `IS_PRIMITIVE` answer true where Calcite answers false: review 3 measured it on the emulator over
  containers holding every kind, undeclared and declared, on main and on this branch alike (`review3-sound/probes`,
  `out6.jsonl`'s `cols` lines). The `WHERE`'s are S's and right since the switch; the column is the translator's until
  S writes it (h37), where the test is written over the path's accessor as the `WHERE`'s is, its body's row
  (`testreads`) saying what it reads.
- **A projected `LIKE` holding `_` is sent over a string that may hold a line terminator** — *medium, a wrong
  answer; the column's, h37, and older than "fail like Calcite", whose checks found it.* The translator writes a
  column's `LIKE` as Cosmos `LIKE` (`CosmosRexTranslator.WriteLike`), refusing an `ESCAPE`, a computed pattern, a
  pattern Calcite's rows leave unread and a bracket, and asks nothing of what the subject may hold, where the service's
  `_` matches each line terminator (`Service.LikeOneOverEachClass`) and Calcite's none
  (`Calcite.LikeReadsItsPatternsUnits`). So `SELECT c."id", CASE WHEN JSON_VALUE(c."DOC", '$.k') LIKE 'a_b' THEN 1
  ELSE 0 END AS v` over `k` declared `{"enum": ["a\nb"]}` sends `(((IS_PRIMITIVE(c.k) ? c.k : null) LIKE @p0) ?
  @p1 : @p2)` under both targets' plans and answers 1 where Calcite answers 0; so do `\r`, U+0085, U+2028 and
  U+2029, `'a__b'` over `"a\r\nb"`, and an enum holding `"axb"` beside, and over `{"type": "string"}` the
  Production plan (the Emulator plan keeps that one in Calcite): 30 wrong statement and target pairs on each emulator,
  measured against Calcite in process on 2026-11-12, alike before "fail like Calcite". A bare `k LIKE 'a_b'` column and a
  `NOT LIKE` the facts do not fold are written by the same writer and planned alike, their answers over a line
  terminator not measured. The `WHERE`'s are S's and right: a `_` there stays in Calcite (*Run 2's declines*, below).
  The proper fix is the column's: S writing it (h37), or until then a bridge question that asks S the leaf question the
  filter asks, over what the projection's facts hold of the subject, as `FoldOf` and `ImageOf` do (`RenderingOracle`),
  and sends the `LIKE` only where every class the subject may hold reads alike; never a C# check of the classes in
  `WriteLike`. It moves projection plans, so it is a pull request of its own, with a planning test and a differential
  case over a declared enum holding `"a\nb"`, and a string beside `"axb"`, for the `CASE`, the bare column and
  `NOT LIKE`.
- **A selected `JSON_VALUE` of a constant document fails the statement over a number or a boolean** — *small, a failure
  where Calcite answers; on `main`.* `SELECT JSON_VALUE('{"a":5}', '$.a')` binds the number `5` as its column
  (`CosmosRexTranslator.TryWriteConstantAccessor`), and the reader, which is told a string, refuses it. The proper fix
  binds the text the accessor answers, as a comparison over one does; it answers right over a string and in a `WHERE`.
- ~~**A filter that raises is reduced as one that keeps nothing**~~ — *done, 2026-11-10.* The reduce asks every row
  false and none raising (`DESIGN.md`, *The reduce asks every row false*).
- **A residual beside a contradicted split loses its raise** — *left for a change of its own after "fail like
  Calcite": an answer where Calcite fails, never a wrong row.* `CosmosFilterSplitRule` writes the residual over the
  pushed filter, so the residual reads only the rows the pushed conjuncts keep. Where those contradict the declaration
  alone and a conjunct kept above may raise, no row reaches that conjunct, whether the pushed filter's request is left
  out or sent (the service finds nothing); one that fails before it reads a row, a type test of anything but a document
  accessor, fails as Calcite does. Beside `JSON_VALUE(c."DOC", '$.status') = 'deleted'` over a required
  `enum: ["active", "archived"]`, `RETURNING INTEGER` over a required string, `UPPER` and a comparison of two properties
  each answer no rows (`CosmosDeclaredFactPlanningTests.ThePartKeptInProcessReadsOnlyWhatTheSplitSends`); planned in
  process beside a contradicted `k`, so does each case "fail like Calcite" stopped reducing — a cast of the text to
  `DOUBLE` over a path declared `["integer", "string"]`, a cast to `BOOLEAN` over a required integer, `NOT IS_DEFINED`
  of a text cast to `VARCHAR`, a cast to `INTEGER`, and a `VARIANT` ordered against a literal (and, on the emulator,
  against a parameter) — each kept in Calcite, or sent, alone. No regression: main reduced the whole filter. Gating the
  lower filter's reduce on the whole condition would only add the request, the answer the same. The choice is between
  keeping such a filter whole in Calcite where its pushed part keeps nothing and its residual may raise — a full read,
  failing as Calcite does — and accepting the split's answer, as the deletions and lowerings below are, and sizing it
  with them (*small*). It is a lowering by the plan's shape, outside "fail like Calcite" with the deletions and
  lowerings below, and the choice is left for a change of its own. More shapes are answered empty with no request
  where Calcite fails, none worse than before "fail like Calcite", which answered each empty by reducing the whole
  filter: a condition sent on
  behalf of a `CASE` and contradicted (`CASE WHEN CAST(n AS BOOLEAN) AND kind = 'C' THEN CAST(body AS INTEGER) = 1
  ELSE FALSE END`, which sends `kind = 'C'`, or a `CASE` whose arm raises beside `kind = 'Z'`), `SUBSTRING` with a
  negative length, a division by zero, a `DATE` cast, `RETURNING INTEGER` arithmetic, a comparison of two properties,
  a parameter (`CAST(… AS ANY) > ?` beside `k = 'z'`), and a cast of a string that parses as no number to `INTEGER`,
  `BIGINT` or `DOUBLE`, or `RETURNING DECIMAL`, beside a contradicted sibling: 95 statements, measured on each
  emulator under both targets' plans. Later runs found more, each again an empty answer with no request where Calcite
  raises and none a wrong row (380 statement-target pairs take the split route on one emulator, 376 on the other): a
  `CASE` whose arm or `ELSE` casts text to `INTEGER` beside a contradicted `k = 'z'`, with three arms, as a simple
  `CASE`, under a `NOT` or beside an `OR`; an arm reached past an earlier one (`CASE WHEN kind = 'C' THEN TRUE WHEN
  kind = 'A' THEN CAST(body AS INTEGER) = 1 AND kind = 'B' ELSE FALSE END`); a cast to `BOOLEAN` under a `NOT`;
  `JSON_EXISTS(c."DOC", 'strict $.o' ERROR ON ERROR)` beside `k = 'z'`, which raises where `o` is missing; an `ANY`
  compared with a parameter beside `k = 'z'` or under a `NOT`; `RETURNING INTEGER` beside `k = 'z'`; a disjunction
  holding a cast to `INTEGER` beside a never-read arm (`(CAST(body AS INTEGER) = 1 OR kind IN ('A', 'B')) AND CASE WHEN
  kind = 'C' THEN … ELSE FALSE END`); and `NOT (CAST(body AS INTEGER) = 1 AND kind = 'C') AND kind = 'C'`, whose
  residual after the split was deleted as redundant before the plan stopped deleting conjuncts. So do a cast
  conjunct beside a never-read arm (`kind IN ('A', 'B') AND CAST(body AS INTEGER) >= -2147483648 AND CASE WHEN kind =
  'C' THEN CAST(n AS INTEGER) = 1 ELSE FALSE END`), and a filter casting text to `INTEGER` written over a subquery
  whose own `WHERE` the declaration contradicts (`SELECT … FROM (SELECT … WHERE kind = 'C') AS x WHERE
  CAST(JSON_VALUE(x."DOC", '$.body') AS INTEGER) = 1`) or is a never-read `CASE`: the filter above is the residual, the
  one beneath sends nothing, and Calcite in process still fails on the cast. Each answers no rows with no request where
  Calcite fails on `"abc"`, measured on both emulators under both targets' plans. Through a connection, Calcite's
  `FILTER_MERGE` makes a filter written over a subquery's filter one `WHERE` before the adapter's rules see it, and
  that `WHERE` takes this route: `kind = 'C'` over a subquery filtering on `CAST(body AS INTEGER) = 1` (ff), with `RETURNING`, a cast to
  `BOOLEAN`, an `OR`, three levels, the middle one a projected column, a `DISTINCT` and a `GROUP BY` between (ffret,
  ffbool, ffor, ff3, ff3mid, ffcol, ffdist, ffgroup; ff3deep, ffdistinct and ffagg under the three rewrites
  `CosmosPlannerTests.PlanToAsync`'s host brings), the deletion shapes dm1 to dm4, dm6, dm8 and dm9, and a semi-join
  over `VALUES` (valsj). So do windows: over winpart, winrank, winbelow, winff and wincase Calcite moves a filter on
  the partition key beneath the window, or drops a window nothing reads, and the filter that then meets the scan
  takes this route. So does a filter over a lateral or an `UNNEST` that reads only the left side's columns, which
  the correlate rule, in a statement that takes the transposition, moves into the left side:
  `(CAST(body AS INTEGER) = 1 AND k = 'C') OR (CAST(body AS INTEGER) = 2 AND k = 'D')` over an `UNNEST` of `tags`
  whose left side keeps `k IN ('A', 'B')` (u3, measured against that host's Calcite with `FILTER_CORRELATE`, which the
  adapter then registered) sends the weaker
  form beside what the left side keeps and computes the casts above it, beneath the correlate. Each answers no rows
  with no request where Calcite fails on `"abc"`, and undeclared answers no rows after one request, the service
  finding nothing, measured on both emulators under both targets' plans. A
  `COUNT` over this route answers `0` where Calcite fails, the host's aggregate over no rows (ffcnt, and dm10
  through a deletion). A converted filter holds the condition as planned, never the `FALSE` the text sends, so `FILTER_MERGE` makes no
  empty `Values` of it (*A side emptied over a filter beneath answers a join beside it*, done). A planning test under
  the host's rewrites, as `PlanToAsync`'s, would pin the route once that change decides the split.
- **A part a subquery's split keeps in process is merged with a filter above it without the part it sends** — *medium,
  a failure where Calcite answers; it predates "fail like Calcite", and with a declaration it is new: `main`'s reduce
  answered no rows.* Where the half sent and the rest are one filter, the split keeps above the rest as written, less
  what Calcite's simplification of the whole condition reads as decided by the half sent (`DESIGN.md`, *What a split
  keeps above the half sent is the condition as written*): `kind = 'A' AND (kind = 'A' OR CAST(body AS INTEGER) = 1)`
  keeps nothing above `kind = 'A'` (`CosmosDeclaredFactPlanningTests.ASiblingSentLeavesNothingInCalcite`). In the host
  Chapter 21 describes, a filter over a subquery's split still does it: `SELECT x."id" FROM (SELECT c."id", c."DOC"
  FROM … AS c WHERE CAST(body AS INTEGER) = 1 AND kind IN ('A', 'B')) AS x WHERE kind = 'C'` (dm7b; dm7d, dm7k, st2,
  and ga20 and ga21 with a `GROUP BY` between) sends `kind IN ('A', 'B')`, deleted as guaranteed where `kind` is
  declared so, and the cast, merged by Calcite's calc pass with `kind = 'C'` alone, fails on `"abc"`, where Calcite
  reads the three together as `FALSE` and answers no rows. Undeclared it fails alike, on `main` too; declared, `main`
  answered no rows, and since the request is decided at the request it is plain pushdown's, measured on both emulators
  under both targets' plans (`CosmosDeclaredFactPlanningTests.APartKeptInProcessIsSimplifiedWithoutThePartSent`). The
  connection the README opens merges the filters first and answers. Over an `UNNEST` a filter over a subquery's filter
  does the same, measured offline: `SELECT y."id" FROM (SELECT c."id", u.t, c."DOC" FROM … AS c, UNNEST(…) AS u(t)
  WHERE m IS NOT NULL) AS y WHERE m IS NOT NULL OR CAST(y.t AS INTEGER) = 1` fails on an element `"x"` where
  Calcite without a filter-correlate transposition answers, the subquery's conjunct moved beneath the traversal and
  the filter above read without it; Calcite with `FILTER_CORRELATE` fails alike. The fix is the filter above read
  beside the predicates the half sent establishes, as `FILTER_REDUCE_EXPRESSIONS` reads a filter's pulled-up
  predicates, or the residual kept beside it; it moves plans of every such stack, and is its own change. Chapter 14.2
  and Chapter 23 record it.
- **A split over a computed projection keeps what Calcite reads otherwise** — *medium, a failure where Calcite answers,
  and an answer where it fails; older than "fail like Calcite", on `main`; over more views planned without a connection
  since the split weakens over a projection, and through the connection over a declared container since the wire weighs
  the document under any name; left for a change of its own.*
  Measured on both emulators under both targets over documents of kind `A` holding a `body` of `"abc"`, declared and
  not unless said. Over a projection whose `z` is the constant `'A'` and `bi` the cast of `body` to `INTEGER`,
  `x.k = 'A' AND (x.z = 'A' OR x.bi = 1)` (p1) sends `kind = 'A'` and keeps the `OR` above the pushed projection, over
  its columns, and fails on `"abc"`, where Calcite in process reads `x.z = 'A'` as true and answers; so do v11, v12,
  v13, v16, v21, v22 and v24 beside the same constant, and, declared only, v8, v17 and `x.z = x.k AND (x.k = 'A' OR
  x.bi = 1)` (p13). Over a `CASE` column `y`, `x.k = 'A' AND (x.y IS NOT NULL OR x.bi = 1)` (v10) answers the rows the
  request returns where Calcite fails. Since the split weakens over a projection, its pair over a view leaves the
  condition kept in process over the view's columns, a typed one read as the reader converts it. Measured offline in a
  probe under both targets against Calcite, planned without a connection, the trimmer first or not, `SELECT t."id" FROM
  (SELECT c."id", c."DOC", JSON_VALUE(c."DOC", '$.n') AS "nt", JSON_VALUE(c."DOC", '$.n' RETURNING DOUBLE) AS "nd"
  FROM products AS c) AS t WHERE t."nt" = '5' OR t."nd" > 6 OR INITCAP(JSON_VALUE(t."DOC", '$.name')) = 'Steel'`
  answers over an integer, text or a boolean at `n`, and a view's `RETURNING BOOLEAN` of `f` ORed with the case fold
  over the text `"true"`, where Calcite's `RETURNING` raises and `main`, reading the expression over the document,
  failed with it. Through the connection the README opens they plan and answer as on `main`; there a condition kept in
  process over a view carrying the document beside a computed column reads a typed accessor of the document from the
  column the residual projection carries for it, as the reader converts it, declared or not:
  `CASE WHEN JSON_VALUE(t."DOC", '$.n' RETURNING DOUBLE) = 3 THEN t."ur" = 'STEEL' ELSE INITCAP(JSON_VALUE(t."DOC",
  '$.name')) = 'Steel' END` over a view computing `UPPER(JSON_VALUE(c."DOC", '$.region')) AS "ur"` answers over an
  integer at `n`, where Calcite's `RETURNING DOUBLE` raises, and where `main` over a declared container read the
  document and raised with it (*The column reader has no reading of its own in the IR*). The fix: keep the residual
  as written only where its reading over the columns is its reading through the expressions, and keep a pushed
  projection's computed columns visible to Calcite above.
- **A filter above a correlate answers where one of Calcite's plans fails** — *small, an answer where one of Calcite's
  plans fails, or a failure where the other answers; never a wrong row; left for a change of its own.* Calcite in
  process takes its `FILTER_CORRELATE` transposition of a `WHERE` over an `UNNEST` or a lateral, or none, while
  `CosmosFilterCorrelateRule` takes it, as Calcite's rule writes it, at every correlate of a statement where, for every
  filter of the statement at every correlate the planner's rules carry it onto where that rule would move a part of it,
  the facts graph answers that nothing the transposition newly evaluates can raise on a document the declaration admits,
  and at none of the statement otherwise (`DESIGN.md`, *The correlate rule takes Calcite's transposition at every
  correlate of a statement, or at none*, says what each test asks). Measured in the host Chapter 21 describes, declared
  and not, under both targets' plans, against that host's Calcite with `FILTER_CORRELATE` added and the same with no
  filter-correlate transposition. Where the transposition is taken, a conjunct moved into a side is evaluated on every
  document or element that side reads, those the correlate returns no row for among them, as with `FILTER_CORRELATE`
  where Calcite's planner takes that transposition, and the test asks such a part only where Calcite reads the whole, or
  a rest, as false: for example `kind = 'A' AND NOT (u.t IS NULL OR CAST(body AS INTEGER) <> 7)` (n1) fails on the
  `body` `"q"` of a document with no element where Calcite without the transposition answers, and a side the
  transposition writes as keeping nothing answers no rows where it fails (u3b, below). An `EXISTS` Calcite writes as a
  correlate is one too, measured offline without a connection: `CASE WHEN INITCAP(JSON_VALUE(t."DOC", '$.name')) =
  'Steel' THEN MOD(JSON_VALUE(t."DOC", '$.n' RETURNING INTEGER), 2) = 1 ELSE … END AND EXISTS (SELECT 1 FROM products
  AS d WHERE JSON_VALUE(d."DOC", '$.k') = JSON_VALUE(t."DOC", '$.k') AND …)` moves the `CASE` into the correlate's left
  and fails on an `n` of `"x"` where Calcite without the transposition answers no row, over the container as on `main`,
  and over a view carrying the document beside a computed column now that the residual projection carries no reading
  that can refuse; through the README's connection its Calcite fails alike. Where it is not taken, the condition is
  evaluated above the correlate as Calcite without the transposition evaluates it: for example `kind = 'B'
  AND ((kind = 'A' AND CAST(u.t AS INTEGER) = 1) OR (kind = 'B' AND u.t = 'x'))` (a1) answers where Calcite with
  `FILTER_CORRELATE` fails on `"x"`. A sub-query's own `WHERE` over a traversal is not transposed where a `WHERE` above
  it would move a part and is not transposed: for example, where nothing declares `n`, so that the `RETURNING` of `n`
  the test above asks can fail, `CAST(u.t AS INTEGER) = 1 AND kind = 'A'` in a sub-query beneath `CAST(body AS INTEGER)
  = 7 AND n > 50 AND (n > 40 OR v.s = '1')` over a traversal of its `more` (ws1k) fails on an element `"x"` of a
  document of kind `B`, where Calcite with `FILTER_CORRELATE` answers. A `WHERE` over a traversal of which
  that rule would move nothing, every conjunct reading both sides, keeps none from moving, so in a `UNION ALL` of
  `CAST(u.t AS INTEGER) = 1 AND kind = 'A'` over `tags` and `u2.t || m = 'x1' AND u2.t || m <> 'x1'` over another
  traversal (fw4) the first moves, and the statement answers as Calcite with `FILTER_CORRELATE` does where Calcite
  without it fails on `"x"`. A condition holding the service's form, which a split writes and Calcite has no body for
  above a correlate, still moves as Calcite's rule moves it in a statement that otherwise moves nothing: measured once,
  through the README's connection, in a `WHERE` over two traversals that Calcite reads as false (a188uw), whose answer
  is that connection's Calcite's. Beside a correlate as anywhere, a part of a condition kept in process reads only the
  rows the part sent returns (Chapter 14.2), so a statement can answer where both of Calcite's plans fail: for example
  `m = '2' AND NOT (u.t IS NULL OR CAST(body AS INTEGER) <> 7)` with nothing declared (ab5), and over a `LEFT JOIN` of
  `tags`, `kind <> 'A'` beside a `CASE` on `CAST(body AS INTEGER)` whose arms agree (b253lu). A
  statement the rule takes because nothing its test asks can raise sends its conjuncts of the document, and can do so
  too: `kind = 'A' AND CAST(body AS INTEGER) = 7 AND (kind = 'B' OR u.t = '1')` (j3n) sends its conjunct on `kind`,
  keeps the cast in process, and over a document of kind `B` holding an element and a `body` of `"q"` answers the row of
  kind `A` where both of Calcite's plans fail on `"q"`, declared and not
  (`CosmosDeclaredFactPlanningTests.AWhereOverATraversalAnswersAsOneOfCalcitesPlansOrOverWhatItSends`). And a
  transposition can prune, before it is reached, something Calcite without it fails on: a term of the `WHERE`, or the
  traversal's own failure over an array holding a value that is neither a string nor a null, or over an object where the
  array is. That is `FILTER_CORRELATE`'s answer where Calcite's planner takes the same transpositions, and neither
  plan's where it does not: `m IS NOT NULL AND CAST(u.t AS INTEGER) > 0` (tk2; tk3 and u18u alike), which the rule
  takes, answers rows where both plans fail on an element `"x"` of a document with no `m`, measured offline; and with
  `n` declared an integer from 0 to 100, ws1k's outer `WHERE` over a sub-query whose `WHERE` over a `LEFT JOIN` of
  `tags` is `CAST(u.t AS INTEGER) = 1 AND CAST(w AS INTEGER) > 50` (ws8) is planned with the transposition beneath
  alone, whose `w` keeps the document holding an element `"x"` from its cast, and the outer `WHERE` above its traversal,
  where a document with a `body` of `"zz"` joins no element of `more`: it answers a row where Calcite with
  `FILTER_CORRELATE`, taking both, fails on `"zz"`, and Calcite without it on `"x"`
  (`AStatementIsTransposedAtEveryCorrelateOrAtNone`). Through the README's connection, where a statement moves nothing,
  that connection's own rules still carry a `WHERE`'s conjuncts onto a traversal beneath a grouping, where they are
  evaluated on its every element as its Calcite does without the transposition: for example `x.id = '1' AND (x.id = '2'
  OR CAST(x.t AS INTEGER) = 7)` over a grouping of an `UNNEST` of an array of `body` and `m`, beneath a lateral (agr1),
  fails on a `body` of `"q"`. Through the README's connection, Calcite's own decorrelation moves
  `kind IN ('A', 'B')` beside the traversal in `kind IN ('A', 'B') AND (kind IN ('A', 'B') OR CAST(u.t AS INTEGER) = 1)`
  (u18b) before any adapter rule reads the condition, and it fails as that connection's Calcite does; so there a
  statement may hold that transposition at one correlate and none at another, as where a `WHERE` over a lateral is moved
  into its side and the traversal beneath keeps its filter on `id` above it (wrn, wj2n and wm6n, whose condition on the
  element keeps the correlate,
  `CosmosConnectionPlanningTests.AConjunctCarriedPastAWindowAJoinOrASampleIsReadAtTheTraversalBeneath`). wr, wj2 and
  wm6, the same with no condition on the element, merge their traversal, which is computed in process (*A traversal
  Calcite's decorrelation merges is computed in process*; `ATraversalCalcitesDecorrelationMergesIsComputedInProcess`).
- **A `WHERE` the correlate rule leaves above an `UNNEST` or a lateral that Calcite evaluates sends none of its
  conjuncts of the document** — *small, a cost, the answer the same but where something in the `WHERE` can fail; new in
  "fail like Calcite", and left for a change of its own.* Where `CosmosFilterCorrelateRule` moves nothing in a
  statement, because something a transposition there or at another correlate of the statement would newly evaluate can
  raise on a document the declaration admits, or holds a term the facts graph has no reading of yet, or is read over a
  row that binds no container (the entries that follow), or the statement reaches the rule's bound of sixteen firings
  over one filter or correlates within one another, each such condition stays above its traversal, and where Calcite
  evaluates that traversal, its request carries none of that `WHERE`'s conjuncts of the document. Measured offline in
  the host Chapter 21 describes, for example: in ws1k (above), where nothing declares `n`, the sub-query's
  `CAST(u.t AS INTEGER) = 1 AND kind = 'A'` reads every document; and
  `l.k2 = 'A' AND l.k2 = 'B' AND CAST(body AS INTEGER) = 7` over a lateral (wf3), which Calcite reads as false, reads
  every document where `body` is declared a string or nothing is declared, since the cast it would move can fail. Where
  something in the `WHERE` can fail, the answer is the one the correlate entry above gives where the transposition is
  not taken: wf3 answers no rows over a `body` of `"q"`. Where the facts graph answers that nothing a test asks can
  fail, the rule takes the transposition: `kind = 'A' AND (kind = 'B' OR u.t = '1')` and
  `u.t = '1' AND u.t = '2' AND kind = 'A'` send `WHERE (c.kind = @p0)` and `kind = 'A' AND kind = 'B' AND u.t = '1'`
  sends no request, declared and not; so does ws1k with `n` declared an integer from 0 to 100,
  `WHERE ((c.kind = @p0) AND (c.n > @p1))`, and wf3 with `body` declared one of `"5"` and `"6"`, `WHERE (c.body = @p0)`
  (`CosmosDeclaredFactPlanningTests.AWhereOverATraversalSendsItsConditionsOnTheDocumentWhereNothingItNewlyEvaluatesCanFail`).
  The fix, sending such a `WHERE`'s conjuncts of the document while Calcite evaluates the whole above, over only the
  documents the request returns as a split's part kept in process is (Chapter 14.2), is a change of its own after "fail
  like Calcite".
- **The correlate rule's test asks a conjunct whole where Calcite without the transposition evaluates the part that can
  fail** — *small, a cost: a request that reads every document.* A conjunct of what a transposition leaves above that
  Calcite's simplification of the whole lacks is asked whole, and a connective never raises only where every operand
  never raises, so an `OR` holding a cast that Calcite without the transposition evaluates on the same rows is asked,
  and the statement declines where the cast can fail: `kind = 'A' AND ((kind = 'B' AND u.t = 'x') OR CAST(body AS
  INTEGER) = 7)` (x3; x9 alike), where `body` is declared a string or nothing is declared. The fix reads such a conjunct
  by its parts: an `evaluated` relation asserted of the simplification's conjuncts, and the parts of a connective that
  add no failure derived over the connectives. About 150 lines, 200 of tests and eight rules.
- **Two truth values compared are read by nothing** — *small, a cost: a request that reads every document.* `(kind =
  'B') = (u.t = 'x')` gives no atom, so a test that asks it may raise: `kind = 'A' AND ((kind = 'B') = (u.t = 'x')) AND
  (((kind = 'B') = (u.t = 'x')) OR CAST(body AS INTEGER) = 7)` (p14; p1, p6 and k5u alike) keeps its `WHERE` above its
  traversal. The fix reads it as Kleene's `(p AND q) OR (NOT p AND NOT q)` under a measured row; the rendering graph
  reads it too, so it needs pins of its own on both targets. About 30 to 40 lines, 150 of tests and one axiom row.
- **A computed column beside a correlate is opaque** — *small, a cost: a request that reads every document.* A
  lateral's or a left projection's column that no accessor reads, `UPPER(JSON_VALUE(c."DOC", '$.body')) AS b2`, binds to
  no path in the correlate rule's question, so a condition over it may raise. The fix inlines such a column, and reads a
  `CASE` of values compared with a literal. About 80 to 100 lines and 150 of tests.
- **An element of a type or a form no row measures reads nothing** — *small each, a cost: a request that reads every
  document.* The binding names a plain `JSON_QUERY`'s element by its type and its traversal's form, both as data, and
  only `UNNEST` of `JSON_QUERY … RETURNING VARCHAR ARRAY`, written `AS u(t)` without ordinality, has a row
  (`Calcite.AVarcharArrayYieldsItsStringsAndNullsAsTheText`, of `VARCHAR` in the form `ARRAY`), measured as a correlate
  over an uncollect of the element alone. The uncollect Calcite's decorrelation merges a traversal into yields
  renderings instead, `30` as `'30'` and `{"a":1}` as `'{a=1}'`
  (`CalciteUnnestMeasurementTests.ATraversalCalcitesDecorrelationMergesYieldsTheRenderingOfEachElement`), so a row for
  any form must say which plan it measured. An element of
  `RETURNING INTEGER ARRAY` or `RETURNING VARCHAR MULTISET` binds and reads nothing, so `u.t IS NULL` over it may raise
  (`CosmosFilterStatementTests`); `StringToArray`'s element, typed `ANY`, stays unbound; and so does an element of an
  element's own array, `StringToArray(CAST(u.e AS VARCHAR))`. Each wants a row measured as the `VARCHAR` one was, about
  30 lines and 60 of tests a type or a form, and about 60 for the nested element. An element that reads as something
  other than the text accessor reads it, as an `INTEGER`'s reads as `RETURNING INTEGER` does, also wants the binding and
  the loader to write that reading.

  **An element of an `ANY` or a `VARIANT` array costs answers, not only a read** — *on `main`; the fix is a reading of
  such an element.* The traversal rule binds the element of `UNNEST(JSON_QUERY(… RETURNING ANY ARRAY))` or `RETURNING
  VARIANT ARRAY` whatever its type, so a conjunct over it is opaque and the rendering graph leaves it to the translator,
  which writes a comparison, arithmetic, a numeric function, a `LIKE` or an equality of its cast to text whole: `e.v =
  0.1` is sent as `JOIN t0 IN c.a WHERE (t0 = @p0)`. Its null test answers as Calcite's does. Measured on the emulator
  at build 478, 420 statements under each target. Over documents of every kind, 16 under the emulator's target and 18
  under Azure's answer where Calcite fails over some of them, which refines the failure, and 20 under each answer
  otherwise where Calcite answers: an `ANY` element compared with a decimal by `=`, `<>` or `IN`, ordered against one or
  added to one (`e.v = 0.1` keeps `[0.1]`, which Calcite compares exactly and drops), `MOD`, `%`, `ABS`, `POWER`,
  `FLOOR` and `CEIL` over numeric text (each drops `["5"]`, which Calcite's arithmetic over `ANY` reads as 5), and a
  `VARIANT` element compared with a text (`e.v = '5'` keeps `["5"]`, which Calcite holds unboxed and drops). Calcite
  fails over every document under a unary minus of any element, and under `Production` a `VARIANT` element ordered
  against a text, where 2 statements under the emulator's target and 4 under Azure's answer; and over containers whose
  declaration makes every element a string or every one a number, where it fails an ordering or arithmetic over strings,
  `LIKE` over numbers, and a cast or `LIKE` of a `VARIANT` element, 35 of 280 under the emulator's target and 41 under
  Azure's answer, where each must fail as Calcite does. The fix gives such an element a reading of its own in the
  binding and the loader, its rows measured as the `VARCHAR` element's were: Calcite's arithmetic and numeric functions
  read numeric text and fail on other text, a boolean or a structure; an `ANY` compared with a decimal compares exactly;
  an ordering or a text function across kinds fails; a `VARIANT` element is unboxed, unequal to every box, and fails
  every cast. The rendering graph then owns the conjunct and declines what it cannot prove, the translator writes no
  comparison, arithmetic, function, `LIKE` or cast of such an element, its null test staying sent, and the traversal
  rule declines the traversal, which Calcite computes.
  `CosmosDifferentialTests.EveryRecordedReadingStillPartsFromCalcite` holds 20 of them until then.

  **A traversal written `WITH ORDINALITY` wants more than a row.** Its element binds with that form, which no row names,
  so fr0 written `WITH ORDINALITY AS u(t, o)` reads every document (`CosmosDeclaredFactPlanningTests`, fr0o). The form
  yields every element, a number, a boolean, an object or an array among them, and raises only over an object where the
  array is, measured as a correlate over its uncollect
  (`CalciteUnnestMeasurementTests.ATraversalWithOrdinalityYieldsEveryElementAndRaisesOnlyOverAnObject`); a
  reading of an element that is no string reads the text of its Java rendering, `{a=1}` for `{"a":1}`, where the text
  accessor reads an object or an array as null. That rendering is no element of the array, so a row made as the
  `VARCHAR` one was is unsound once `items` is read: the instance rule carries what `items` states of every element to
  it, and with every element stated a boolean, `CAST(u.t AS INTEGER) = 1` is judged never to raise where Calcite raises
  `NumberFormatException` on `"true"`. So the row also wants the instance rule keyed by what a form yields, the element
  itself for `ARRAY` and its rendering for `ARRAY WITH ORDINALITY`, which no fact of every element reaches; or a reading
  of the rendering where it differs from the text accessor, over an object and an array, in the vocabulary and written
  by the binding and the loader. About 60 to 80 lines and 100 of tests, with pins that hold a stated element fact
  against Calcite's ordinality traversal. Its ordinal reads nothing either (the next entry).
- **The ordinal of a traversal written `WITH ORDINALITY` reads nothing** — *small, a cost: a request that reads every
  document.* The correlate rule's question binds such a traversal's element (the entry above) and leaves its ordinal
  unbound, since it is no path of the document, so the loader reads it as opaque and a condition over it may raise:
  `kind = 'A' AND (kind = 'B' OR u.o = 1)` over `UNNEST(…) WITH ORDINALITY AS u(t, o)` (frord) reads every document,
  and `kind = 'A' AND kind = 'B' AND u.o = 1` (frordkk) sends a request that reads every document where frkk, which
  compares the element of a plain traversal, sends none, declared and not, under both targets
  (`CosmosDeclaredFactPlanningTests`). Calcite numbers the ordinal from 1 on every row the traversal yields
  (`CalciteUnnestMeasurementTests.ATraversalWithOrdinalityYieldsEveryElementAndRaisesOnlyOverAnObject` pins 1, 2 and 3),
  and a `LEFT` correlate pads it with null where the array yields nothing, as it pads the element, so such a comparison
  never fails in process. Reading it wants a term of its own beside `Yield`, stated by a measured row an integer from 1
  or the null a `LEFT` correlate pads with, bound by the walk to its traversal, read by the loader as typed, and given a
  reading for a comparison and a cast of it; and that term needs a step beside the yielded one, through the segment, the
  document path, the theory's spelling and every writer's refusal. About 60 to 100 lines and 100 of tests, built with
  the `WITH ORDINALITY` row above or on its own.
- **The facts graph reads no call, and no comparison of two places** — *small, a cost: a request that reads every
  document.* `u.t = CAST(CAST(body AS INTEGER) AS VARCHAR)` (w13) and `CAST(u.t AS INTEGER) = CHAR_LENGTH(body)` (p1)
  give no atom, so a test that asks one may raise, w13's under every declaration. The reading is the one *A comparison
  of two paths, a call, and a parameter over a cast of a raw value read as "may raise"* asks for. About 100 lines, 150
  of tests and two to four rules.
- **A correlate's left side that binds no container** — *small, a cost: a request that reads every document, or a
  condition kept above its traversal.* The correlate rule's question reads the correlate's row through the binding walk,
  which reads neither a join nor a grouping by a `ROLLUP` or `GROUPING SETS`, so over a left side that is either the row
  binds no container, the question cannot be read, and a test with something to ask declines
  (`CosmosImplementorTests.ACorrelateOverAJoinOrAGroupingBySetsBindsNoContainer`). Over a grouping by grouping sets
  beneath a lateral, `(NOT (CAST(l.t2 AS INTEGER) > 0 OR x.k = 'B') OR x.k IN ('A', 'B')) AND x.k = 'A'` (gsf) is not
  transposed (`AWhereOverATraversalAnswersAsOneOfCalcitesPlansOrOverWhatItSends`). Over `items AS c JOIN items AS d ON
  c.id = '9'`, `m = '1' AND (c.id = '9' OR u.t = '1')` (jn1) leaves above an `OR` that Calcite without the transposition
  reads as true over the join's condition, so its test asks it, and declines, though the `OR` only compares the element
  with a text constant; in the host Chapter 21 describes the join's scans read every document whether the rule takes the
  transposition or not, so declining keeps the `WHERE` above the traversal and sends the same requests. r3a, the same
  with a cast of the element in the `OR`, declines too
  (`AWhereOverATraversalSendsItsConditionsOnTheDocumentWhereNothingItNewlyEvaluatesCanFail`,
  `TheTraversalsWhoseRequestsThePinsHoldAreCalcites`). The fixes: read a grouping-set key as its path's value or null,
  about 60 lines and 100 of tests (gs1, gso and ag1 also wait on *Facts about array elements*); and bind the fields of
  the side of a join that holds the correlate's array, leaving the other side's opaque, an estimate no probe has
  measured of about 40 to 60 lines and 80 of tests. Neither adds a rule.
- **A lateral's `RETURNING` column is read as its conversion** — *small, a cost: a request that reads every document.*
  The question reads `JSON_VALUE(c."DOC", '$.n' RETURNING INTEGER) AS n2` as that `RETURNING` of `n`, so `l.n2 = 3` may
  raise where `n` may hold a string, though the lateral's projection converts it, in both of Calcite's plans, before any
  condition reads it, and only where the lateral's own `WHERE` keeps the row. The fix reads it as a path of its own,
  narrowed to the type's kinds under a measured row. About 50 to 70 lines, 100 of tests, two rules and one axiom row.
- **An equality with an outer row's correlation variable is opaque** — *small, a cost: a request that reads every
  document; none measured.* `d."id" = c."id"` in an `EXISTS` is read as the outer row's field, which the question's
  binding resolves only for the correlate's own row, so a test that asks it may raise. None has been met outside
  Calcite's simplification of the whole, where it is not asked. The fix binds it to the outer row's path. About 40 to 60
  lines and 80 of tests.
- **A traversal the README's connection pushes compares an element Calcite's traversal fails on** — *small, an answer
  where Calcite fails; older, the same at "fail like Calcite".* Through the connection the README opens, the adapter
  pushes a traversal (`JOIN t0 IN c.tags`) only where a condition on the element alone keeps Calcite's correlate and the
  adapter can send it for the target (Chapter 11.2): `kind = 'A' AND u.t = '1'` sends `… JOIN t0 IN c.tags WHERE
  ((c.kind = @p0) AND (t0 = @p1))`, `u.t = '1'` sends `… WHERE (t0 = @p0)`, and rd5 sends the element's null test beside
  the comparison (`CosmosConnectionPlanningTests.ATraversalWhoseConditionOnItsElementStandsAloneIsSentAsATraversal`).
  Each carries the difference: over `[30]`, `[{"a":1}]` or an object where the array is, the service compares the
  element and answers, where Calcite's correlate of `RETURNING VARCHAR ARRAY` in process fails on it with an
  `InvalidCastException`, with `FILTER_CORRELATE` or without; and an equality or an ordering over an `INTEGER ARRAY`
  answers no row over string elements where Calcite raises, and one over a `BIGINT`, `DOUBLE` or `REAL ARRAY` answers
  over stored integers, which Calcite's correlate holds as `Integer` and fails on; measured on an EN20261123 emulator
  beside Calcite's own plan. Of a1, fr0, px5, pz2, pz4, rd5 and ws7, which a probe once measured so offline, only rd5
  still pushes: the rest hold no condition on the element alone that keeps their traversal at the service, so Calcite's
  decorrelation merges it, the first of two for px5, pz2 and ws7, and they are computed as Calcite computes them (*A
  traversal Calcite's decorrelation merges is computed in process*). A condition on the document carried into such a
  request can also keep a document from the traversal Calcite fails on: wrn, wj2n and wm6n, which hold `u.t IS NOT NULL`
  beside the traversal, send `c.id = @p0` beside `JOIN t0 IN c.tags` where Calcite's filter on `id` sits above its
  traversal, and over a document holding `[1]` answer where Calcite's plan raises
  (`AConjunctCarriedPastAWindowAJoinOrASampleIsReadAtTheTraversalBeneath`). Left for a change of its own.
- **A traversal Calcite's decorrelation merges is computed in process** — *a cost: a request that returns whole
  documents where the service applied a condition or a count; new at build 427.* Through a connection that decorrelates,
  as the README's does, Calcite's decorrelation merges a correlate over an `UNNEST` into an `Uncollect` with
  pass-through fields, which nothing binds or converts (`DESIGN.md`, *A traversal Calcite's decorrelation merges*): a
  plain traversal and its `COUNT(*)`, two traversals, `LEFT JOIN … ON TRUE`, `WITH ORDINALITY`, and a `WHERE` whose
  element term sits inside an `OR` beside a term of the document among them. A lateral holding a filter, a `FETCH` or a
  computed column, and `EXISTS`, `IN` and scalar sub-queries keep the correlate, and so does a conjunct on the element
  alone that the decorrelation moves into it first. It moves none that itself holds a sub-query, as an `IN` list of
  twenty values or more does in Calcite's plan, and none past a join on a key Calcite computes: `… CROSS JOIN UNNEST(…)
  AS u(t) JOIN items AS d ON JSON_VALUE(d."DOC", '$.m') = c."id" WHERE u.t = '1' AND c."id" = '1'` sends neither
  condition and reads the whole container, where build 421 sent both. So the request reads whole documents, filtered
  only by the conditions on the document the decorrelation moved beneath the traversal, and the traversal runs in
  process (`CosmosConnectionPlanningTests.ATraversalCalcitesDecorrelationMergesIsComputedInProcess`). Measured over
  1,000 documents on an EN20261123 emulator: fr0 returns 500 whole documents (381 KB) where its request before returned
  100 element rows (68 KB); `COUNT(*)` over a traversal returns all 1,000 documents (762 KB) where the service counted,
  against the same connection with decorrelation off, which stands in where no pin holds the request before; and a plain
  traversal returns less than before, 762 KB where it returned 1.98 MB, since its request carried the document on every
  element row. a1, px5, pz2, pz4, ws7 and w13 likewise send no condition on the element. The emulator charges one unit a
  page whatever it reads, so these are measured in documents and bytes; no request charge was measured. What closes it:
  the form bound and converted as `JOIN … IN`, its pass-through fields the projection; a measured row of its own, since
  its element is a rendering where the service's element is the JSON value, or, where a grouping or a `DISTINCT` reads
  it raw, the value itself, which fails where it is no string, so fr0 over `{"kind":"A","tags":[1]}` answers the element
  `'1'` in Calcite's merged plan where `JOIN t0 IN c.tags WHERE … (t0 = @p1)` returns nothing, and the row decides where
  a pushed comparison agrees
  (`CalciteUnnestMeasurementTests.ATraversalCalcitesDecorrelationMergesYieldsTheRenderingOfEachElement` measures it,
  with no row); a form key that tells this traversal from the correlate's, since the two yield differently; and a filter
  on pass-through fields moved beneath it. It belongs to Stage 3's converter, whose inventory of the forms
  `CosmosUnnestRule` converts is to name a correlate's inner, left and ordinality forms; this form must join them. About
  150 to 250 lines and 200 of tests, the row and its measurement among them.
- **A grouping of seven fields or more fails where one is not `Comparable`** — *a failure as Calcite's own plan fails.*
  The key Calcite builds for it casts each field to `Comparable`, so the statement raises `InvalidCastException` where
  one holds a value that is not, the partition key's `VARIANT` column holding a value or an array. An aggregate that
  groups its input's whole row and computes nothing builds no key and answers, as a `DISTINCT` of seven columns with no
  traversal does. Measured through the README's connection on an EN20261123 emulator beside Calcite's own plan, over
  containers declared and not where a document holds a partition key value. Both plans raise over `SELECT DISTINCT *` of
  a traversal written `WITH ORDINALITY`, also one written `LEFT JOIN … ON TRUE` or under `WHERE u.t = '1'`, which keeps
  the correlate, and over `SELECT DISTINCT *` of the traversals of two arrays, or of one where the partition key has two
  paths or more: the array Calcite's decorrelation puts beside the row leaves the grouping seven fields or more but not
  the whole row. Decorrelated or not, both raise over an aggregate grouped by seven keys, the partition key's column or
  `JSON_QUERY(c."DOC", '$.tags' RETURNING VARCHAR ARRAY)` among them, with a traversal or without, and over an
  `INTERSECT` of seven such columns planned as a grouping; an aggregate by six answers, as does one over the container
  alone whose keys hold `id` and every partition key column, whose grouping Calcite drops. A join on the partition key's
  column raises too, a merge join, which sorts on it, whatever the number of its keys, and a hash join on seven. The two
  plans can part. Over declared paths a `GROUP BY` of seven keys sent to the service answers where Calcite raises, and
  an `INTERSECT` whose sides the service groups raises where Calcite groups nothing and answers. Over containers of
  thirty documents with nothing declared, an `INTERSECT` with a side the adapter sends as a traversal, as one under
  `WHERE u.t = '1'`, groups nothing and answers where Calcite groups and raises.
  `CalciteUnnestMeasurementTests.ATraversalCalcitesDecorrelationMergesYieldsTheRenderingOfEachElement` measures the
  `DISTINCT` with no adapter, merged and over the correlate a condition on the element keeps. What closes it: a fix to
  the key in Calcite or calcite-dotnet, which that test then shows; for the `DISTINCT` of the merged form alone, also
  the adapter binding that form (the entry above). Binding would answer where Calcite's merged plan fails, so whether
  "fail like Calcite" holds the adapter to this failure is decided with the binding, not assumed.
- **Selecting a sub-select's array and then its element fails** — *a failure as Calcite's own plan fails; new at build
  427.* Through the README's connection on an EN20261123 emulator, `SELECT * FROM (SELECT c."id", JSON_QUERY(c."DOC",
  '$.tags' RETURNING VARCHAR ARRAY) AS a FROM items AS c) AS v, UNNEST(v.a) AS u(t)` raises `InvalidCastException`,
  `Flat3List` to `System.Object[]`, in the adapter's plan and in Calcite's own, whatever the elements are. The
  uncollect Calcite's decorrelation merges the traversal into then yields just the columns the statement selects, so it
  is the plan's root, with no projection above it, and calcite-dotnet reads a root's row as an array where an
  uncollect's is a list. The same columns named in that order, the `WITH` form, `LEFT JOIN … ON TRUE`, `WITH
  ORDINALITY`, two arrays, an `ORDER BY` and a `FETCH FIRST` raise alike, and a `UNION ALL` of two raises
  `IllegalStateException`. Selecting the element first or leaving the array out answers, as do, over strings, a
  condition on the element alone, which keeps the correlate, and every form with decorrelation skipped.
  `CalciteUnnestMeasurementTests.ATraversalCalcitesDecorrelationMergesYieldsTheRenderingOfEachElement` measures it with
  no adapter. What closes it: calcite-dotnet reading the root's row as the root yields it, or the adapter binding the
  merged form (*A traversal Calcite's decorrelation merges is computed in process*).
- **An `UNNEST` of `StringToArray` fails through the README's connection** — *small, a failure where a planner a host
  builds answers; older, measured the same at build 420.* Through a connection that decorrelates, as the README's does,
  Calcite's decorrelation moves the array of `UNNEST("StringToArray"(JSON_QUERY(c."DOC", '$.tags'))) AS t` into a
  projection on the correlate's left, which nothing pushes, so the call is evaluated in process and fails with
  *StringToArray is evaluated by the service and has no in-process body*: a plain traversal, its `COUNT(*)`, one under a
  `WHERE` on the document and one with a condition on the element alone, `CAST(t AS VARCHAR) = 'x'`, alike, on both
  targets. With that decorrelation skipped, the same statements send `… FROM items c JOIN t0 IN c.tags` with their
  conditions beside it, as a planner a host builds sends them (`CosmosPlannerTests`). Chapter 11.2 and Chapter 23 say
  so, and name `JSON_QUERY … RETURNING … ARRAY` as the spelling to traverse with there. Left for a change of its own.
- **A statement that reads nothing of a traversal's element fails to plan beside a correlated sub-query of its `WHERE`**
  — *small, a failure as Calcite's own plan fails; older, the same at every build measured from 398 to 439.* `SELECT
  COUNT(*) FROM items AS c CROSS JOIN UNNEST(JSON_QUERY(c."DOC", '$.tags' RETURNING VARCHAR ARRAY)) AS u(t) WHERE EXISTS
  (SELECT 1 FROM items AS d WHERE d."id" = c."id")` raises *Index was outside the bounds of the array* in both plans,
  and so do `SELECT c."id"`, a `GROUP BY` or a `DISTINCT` of it in place of the count, and a `NOT EXISTS`, a correlated
  `IN` or a comparison with a correlated scalar sub-query in place of the `EXISTS`. A statement that reads the element
  anywhere, as `COUNT(u.t)` does, plans. Calcite alone raises the same in `RelFieldTrimmer`, with no adapter,
  decorrelating or not. What closes it: a fix to Calcite.
- **A traversal kept as a correlate fails beneath an operator of Calcite's `Enumerable` convention** — *small, a failure
  as Calcite's own plan fails; older, the same at build 421.* Through the README's connection on an EN20261123 emulator,
  over a container of seven documents with nothing declared, `SELECT c."id", u.t, COUNT(*) OVER (PARTITION BY
  JSON_VALUE(c."DOC", '$.m')) AS n FROM items AS c CROSS JOIN UNNEST(JSON_QUERY(c."DOC", '$.tags' RETURNING VARCHAR
  ARRAY)) AS u(t) WHERE u.t < 'b' AND c."id" IN (SELECT d."id" FROM items AS d CROSS JOIN UNNEST(JSON_QUERY(d."DOC",
  '$.tags' RETURNING VARCHAR ARRAY)) AS z(t) WHERE z.t < 'b')` raises `NullReferenceException` in both plans. The
  planner computes the window in that convention there, and calcite-dotnet's `ClrCursorToEnumerableConverter` raises it
  implementing the plan, before a document is read, where a `ClrCursorCorrelate` stands beneath it. What closes it: a
  fix to calcite-dotnet.
- **No lookup join is planned over a container side that holds a traversal through the README's connection** — *small, a
  cost: a request that reads every document the traversal's side keeps; older, the same at build 421.* `SELECT k.a,
  q."id" FROM (VALUES ('1'), ('2')) AS k(a) JOIN (SELECT c."id" FROM items AS c CROSS JOIN UNNEST(JSON_QUERY(c."DOC",
  '$.tags' RETURNING VARCHAR ARRAY)) AS u(t)) AS q ON q."id" = k.a` plans a hash join in process at every size from 0 to
  100,000 documents, declared or not, under both targets, whether the traversal is sent, as with `WHERE u.t = '1'` in
  the sub-select, or computed in process; with no traversal, or with the join written first and its rows traversed, the
  lookup join is planned. `CosmosLookupJoinTests.ALookupOverATraversalRestrictsTheDocumentAndKeepsItsElements` pins the
  join over a traversal in a planner a host builds, as Chapter 12.1 describes it. The cause was not looked for.
- **The correlate's transposition moves a `RETURNING REAL` comparison beneath a traversal as one that cannot raise** —
  *small, a failure where Calcite answers; older over a plain view or the container, and over a view computing a column
  since the split weakens over a projection.* Planned with the adapter's rules, Calcite's field trimmer first or not,
  `SELECT t."id" FROM (SELECT c."id", c."DOC" FROM products AS c) AS t, UNNEST(JSON_QUERY(t."DOC", '$.tags' RETURNING
  VARCHAR ARRAY)) AS u(e) WHERE JSON_VALUE(t."DOC", '$.n' RETURNING REAL) > 1 AND INITCAP(JSON_VALUE(t."DOC", '$.name'))
  = 'Steel'` fails with an `InvalidCastException` (integer or double to float) over four documents holding a number at
  `n` and no element at `tags`, where Calcite answers no row for them, and so does the same over the container. Over a
  view that also computes `INITCAP(JSON_VALUE(c."DOC", '$.region')) AS "ic"`, where `main` selected `n` as a column the
  reader converts and failed only with the trimmer, the split's pair over the view's projection leaves the comparison to
  Calcite's calculation beneath the traversal and fails with the trimmer or without, and so where the condition
  compares the view's column, `t."ic" = 'North'`, in place of the case fold. Through the connection the README opens
  these do not fail where Calcite's own plan answers. `CosmosFilterCorrelateRule` asks the facts graph whether the
  comparison can raise, is told no, and moves it beneath the traversal, into the calculation over the left side, which
  evaluates it on every document; Calcite evaluates it only on the rows the traversal yields, and its `RETURNING REAL`
  in process raises over a stored number. Measured offline in a probe against Calcite over the same documents. The fix
  gives the facts graph what Calcite's `RETURNING REAL` raises over, measured as a row, so that it answers that the
  comparison can raise and the transposition keeps it above.
- **Through a connection, a term the reduce derives from a condition of both sides is moved beneath a correlate** —
  *small, a failure where Calcite answers, and an empty answer where it fails; older, `main` the same but for one
  statement.* Through a connection that runs Calcite's default rules, as the README's does,
  `FILTER_REDUCE_EXPRESSIONS` reads a conjunct of both sides beside the conjuncts of one side and derives a term of
  either side alone, which the transposition then moves into that side, where it is evaluated on every row that side
  reads, whatever the other side holds for it: a term of the document on every document the request returns, and a
  term of a lateral beside the lateral's own `WHERE`. Measured
  on both emulators under both targets' plans, against that connection's own Calcite, for example: `kind = 'A' AND
  ((kind = 'B' AND u.t = 'x') OR CAST(body AS INTEGER) = 7)` over an `UNNEST` of `tags` (x3) fails on a `body` of `"q"`
  where that Calcite answers, as on `main`; and `CAST(u.t AS INTEGER) > 0 AND ((kind = 'B' AND u.t = 'q') OR CAST(body
  AS INTEGER) = 7) AND kind = 'A'` with nothing declared (w2) answers no rows after a request where that Calcite fails on
  an element `"x"`, where `main` took a plan that kept the term above and failed as Calcite does; and over a lateral
  of `body` where `m = '1'` and an `UNNEST` of `xs`, `kind = 'A' AND (kind = 'B' OR CAST(l.t AS INTEGER) = 1)` (h3) fails
  on a `body` of `"abc"` of a document of kind `A` whose lateral returns no row, where that Calcite answers, as on
  `main`, the term read down to `CAST(l.t AS INTEGER) = 1` and moved into the lateral. A statement the correlate rule
  would take because nothing its test asks can raise is covered as any it takes: its test reads the condition as
  registered and asks nothing of a term the reduce derives later. The fix is a
  transposition that leaves above a term the connection's reduce rules derive from a condition reading both sides, a
  change of its own after "fail like Calcite".
- **Through a connection, a filter above the half sent is reduced with what that half holds** — *small, an answer
  where Calcite fails; older than "fail like Calcite", the same on `main`, and left for a change of its own.* Through a
  connection that runs Calcite's default rules, as the README's does, `FILTER_REDUCE_EXPRESSIONS` reduces the filter a
  split leaves in Calcite with the condition of the `CosmosFilter` beneath it as a predicate pulled up, which Calcite in
  process, sending nothing, never reads; and `RexSimplify` reads a pulled-up boolean's own null test as true. Over
  `flag` a boolean and `body` a string, `flag AND ((flag IS NOT NULL OR CAST(body AS INTEGER) = 1) IS NOT TRUE)` is an
  empty `Values`, no rows and no request, and `flag AND (flag IS NOT NULL OR CAST(body AS INTEGER) = 1)` sends `flag` and
  keeps nothing of `body` in Calcite, answering the rows the request returns, declared or not, where that connection's
  own Calcite fails on `"abc"` (measured on both emulators under both targets' plans;
  `CosmosConnectionPlanningTests.AFilterAboveTheHalfSentIsReducedWithWhatItHolds`). The host Chapter 21 describes
  evaluates the cast. A `DELETE` of that shape removes what Calcite fails on: `k = 'a' AND (k IS NOT NULL OR
  CAST(body AS INTEGER) = 1)` empties the partition. A lowered side read as false beside a join is the same reading
  (*A lowering removes a raise Calcite would make*), and so is a split side read as false beside one: `SELECT a."id"
  FROM (SELECT c."id" FROM … AS c WHERE kind = 'A' AND NOT (kind IS NOT NULL OR CAST(body AS INTEGER) = 1)) AS a JOIN
  (SELECT d."id" FROM … AS d WHERE CAST(body AS INTEGER) = 7) AS b ON a."id" = b."id"` plans an empty `Values` and sends
  nothing, declared and not, under both targets, where that connection's Calcite fails on `"abc"` (f4, `main` the same).
  So is a `CASE` whose planning form is sent beside a disjunct its arm repeats: `CASE WHEN kind = 'A' THEN m = '1' ELSE
  FALSE END AND (m = '1' OR CAST(body AS INTEGER) = 1)`, with `m` `"1"` or `"2"` (c1), sends `kind = 'A' AND m = '1'`,
  and the reduce reads the `OR` away beside it, answering the rows the request returns where that connection's Calcite
  fails on `"abc"`, under both targets (c1, c2, c5, c6 and c9 declared, c6 and c1x undeclared; `main` the same). The fix
  keeps the filter above from reading what the half sent holds as a predicate, which moves that connection's plans.
  Chapter 14.2 and Chapter 23 record it.
- **A filter on a grouping's key stays above a grouping that computes a cast** — *medium, a failure where Calcite
  answers no rows; plain pushdown's, with a declaration or without one, and with one new: `main` answered no rows.*
  `SELECT x.k, x.m FROM (SELECT kind AS k, MAX(CAST(body AS INTEGER)) AS m FROM … AS c WHERE n = '1' GROUP BY kind) AS
  x WHERE x.k = 'B'` (ga25), over a document of kind `A` with `n` 1 and a `body` that is no number: the plan keeps
  `x.k = 'B'` above a `ClrCursorAggregate`, which computes the `MAX` for the group of `A` and fails, where Calcite in
  process moves the filter beneath the grouping, computes the cast for `B` alone and answers no rows. The declared and
  undeclared plans are the same; undeclared `main` fails alike. Which side of the grouping the filter takes is chosen
  by cost, so the split's fix above would not close it. The fix is the plan keeping such a filter beneath a grouping
  that computes something that may raise, the facts graph asked `never raises` of what the grouping computes over the
  groups the filter drops; its own change. Chapter 14.2 and Chapter 23 record it.
- **A conjunct the translator keeps still sends what the rendering graph declines elsewhere** — *medium, wrong answers
  left, until each term leaves the translator.* A conjunct holding an opaque term (a stored date's `SAFE_CAST` or
  `TRY_CAST`, geography, full text, a function the plan does not read such as `FLOOR`, a `CASE` whose value is compared,
  a unary minus, a `CARDINALITY`, a `COALESCE` or `CASE` as an operand of arithmetic, a parameter's own null test, or a
  term over an element of an `ANY` or `VARIANT` array, whose wrong answers *An element of a type or a form no row
  measures reads nothing* lists) or a `UUID` cast compared with a parameter is the translator's whole
  (`RenderingFamily.Owns`), so a comparison the rendering graph declines as a correctness fix where the conjunct is its
  own is written in it as before; a term the translator refuses, a parse among them, takes its conjunct into process
  whole, and under `Emulator` the null test of a parameter that may hold text is one (`WriteDynamicParam`). So a
  remainder or a sum compared in such a conjunct is the service's: `MOD(-j, k) = 1` is sent as `(((-c.j) % c.k) = @p0)`
  and answers where Calcite fails at a zero divisor, and `-(j * 2) = 2` drops a `j` of 2147483647 that Calcite keeps;
  measuring the unary minus would let the graph read it and decline it. A parameter's null test is what the optional
  filter `? IS NULL OR x = ?` writes, and what Calcite makes, through a connection, of `IS NOT DISTINCT FROM ?` and `IS
  DISTINCT FROM ?`, `(x IS NULL AND ? IS NULL) OR x = ?` and `(x IS NOT NULL OR ? IS NOT NULL) AND (x = ?) IS NOT TRUE`,
  the conjunct holding it written whole or computed in process accordingly, and the second's truth test the rendering
  graph's; a lone surrogate bound there may fail by name where Calcite answers, and over `REAL` the first answers where
  Calcite fails (`docs/08`, 8.4 and 8.7; `docs/23`;
  `CosmosConnectionPlanningTests.ADistinctnessTestOfAParameterLeavesItsNullTestToTheOlderWriter`). Older than 3B; the
  proper fix is the rendering graph reading the null test, which Stage 3 brings with values known at bind (the re-plan's
  PR 3). The partition key's `VARIANT` ordered against a parameter is sent as `(c.ref < @p0)`, no recheck, where the
  key's declaration proves its order — under `Production` where it holds no string or only characters below U+D800,
  under `Emulator` where it holds no string — though Calcite fails to compile it. A `VARIANT` compared with a parameter
  by `=` is sent under both sets whatever the key's declaration, and through Calcite's own driver, which hands the bind
  the value as it came, the service keeps the documents holding it where Calcite keeps none; so is one with a number
  cast to `VARIANT`: `c."$.category" = CAST(42 AS VARIANT) OR FLOOR(x) = 1` is sent as `((c.category = @p0) OR
  (FLOOR(c.x) = @p1))` and keeps a stored 42, where Calcite compares a `BIGINT`'s box with an `INTEGER`'s and drops it.
  On Azure `REVERSE` of a property compared with a parameter is sent: `REVERSE(c.s) = @p0` keeps nothing in Azure's
  filter where the value holds a character beyond U+FFFF, where Calcite keeps the document reversed to it, and no other
  comparison with such a value is vouched for (`Service.ReverseComparedWithASupplementaryValueKeepsNothing`;
  `CosmosParameterSwitchPlanningTests.AReverseComparedWithAParameterBesideATermThePlanDoesNotReadIsWrittenWholeOnAzure`).
  Arithmetic over a number or a numeric function of one, a `DOUBLE` comparison over a path that may hold an integer past
  2^53, a `REAL` comparison and a `TINYINT` comparison, each against a parameter, are sent as before, the last two
  answering where Calcite fails, `RETURNING REAL` and `RETURNING TINYINT` boxing no number, and on Azure so is a type
  test of a parameter through a schema's own functions, `IS_STRING(@p0)`, and under both sets one of a promoted column,
  `IS_STRING(c.id)`, or of the document column, `IS_DEFINED(c)`, none having an in-process body, so Calcite's plan fails
  (`CosmosConnectionPlanningTests.ATypeTestInAConditionTheOlderWriterKeepsIsWrittenAsBefore`,
  `CosmosConnectionPlanningTests.ATypeTestOfTheDocumentColumnFailsAsCalcitesPlanUnderBothTargets`). The document column
  compared, with a parameter, a literal or another column, or matched by `LIKE`, is sent as the document, `(c > @p0)`,
  which the service compares with a string as nothing, and under `<>` as unequal, keeping every document, where Calcite
  compares the document's JSON text (`CosmosParameterSwitchPlanningTests.TheDocumentColumnComparedIsComputedInProcess`).
  The translator refuses an anchored verdict there, so a `VARIANT` ordering over an undeclared key, or one whose strings
  may hold a unit from U+E000, takes its conjunct into process, which fails as Calcite does. No input of the census
  holds one. Beside the arm until h26; beside an opaque term until the term leaves the translator, a stored date's
  `SAFE_CAST` with 3C, geography and full text with 3E, and h42 at the latest.
- **A select list's condition still sends what the rendering graph declines in a filter** — *medium, wrong answers left,
  older than 3B; with 3D.* A condition in a select list, a sort key or a grouping key, a `CASE`'s, a `NULLIF`'s or an
  `IN` projected as a column, is the translator's, written whole as before, the rendering graph reading filters alone
  until 3D. So what a filter computes in process as a correctness fix is sent there. The document column compared, in an
  `IN` or in a `NULLIF`, is sent as the document: measured on both emulators under both targets' plans,
  `CASE WHEN c."DOC" = ? THEN 'y' ELSE 'n' END` answers `'n'` bound to the document's own text, `CASE WHEN c."DOC" > ''`
  answers `'n'` for every document, where Calcite compares the text, and `COALESCE(NULLIF(c."DOC", ?), 'same')` fails
  reading the document where a string is wanted, where Calcite answers. The partition key's `VARIANT` compared with a
  parameter, bound to a category, answers `'y'` for that category's documents where Calcite answers `'n'` for every row;
  `JSON_VALUE(… RETURNING INTEGER) + 2147483647 < ?` answers otherwise where Calcite's `INTEGER` sum wraps; and a `REAL`
  comparison, and a `DOUBLE` one over a path that may hold a whole number, with a parameter answer where Calcite fails
  reading the number. A comparison of the document column projected alone is computed in process only against a
  parameter: against a literal or another column it is sent as the document, `c."DOC" > 'a'` as `(c > @p0)`, and an `IN`
  holding both sends the literal's equality and computes the parameter's in process. A `LIKE` of it with a literal
  pattern may be sent too, `c."DOC" LIKE '{%'` as `STARTSWITH(c, @p0)`. Main sends the same texts
  (`CosmosParameterSwitchPlanningTests.ASelectListsConditionIsWrittenWholeAsBefore`).
  The fix is the select list's condition read through the rendering graph, which reads the document column as its text
  (`SqlValue.Json`) and proves no form of the rest: 3D's.
- **A deletion stops evaluating a conjunct that may raise** — *small, an answer where Calcite fails.* `Redundant`, and
  every conjunct a deletion drops, removes the conjunct's evaluation with it; population D's redundancy check lets a
  raise pass (`PopulationD`, its *Redundancy* check). Ask `never raises` of the conjunct before deleting it, which reads
  no parameter's conversion; the bind converts a deleted one's that Calcite's plan reads (`CosmosQuery.Unsent`). The
  never-read arm no longer depends on it: its `FALSE` is asked of the WHERE as written, a deleted conjunct among it
  (`CosmosDeclaredFactPlanningTests.AnArmBesideADeletedConjunctThatMayRaiseIsNotWrittenFalse`), so a deletion beside
  it is sent rather than answered empty with no request. A projected `CASE` condition deletes too, in the text sent:
  `CASE WHEN NOT (CAST(body AS INTEGER) = 1 AND kind = 'C') THEN 1 ELSE 0 END` sends its condition as `TRUE`, cast and
  all, so the column answers `1` where Calcite fails
  (`CosmosDeclaredFactPlanningTests.AProjectedConditionIsFoldedOnlyWhereNoPredicateOfItsExpressionRaises`; `docs/23`),
  and a filter above it, `WHERE x.v = 0`, or `x.v IS NULL` over `THEN 1 END`, keeps none of the rows the request
  returns: an empty answer after a request where Calcite fails, measured on both emulators under both targets' plans,
  which is more than an answer. Where the filter above merges with the column, the deletion is the filter's own, and
  `CASE WHEN NOT (…) AND CASE WHEN kind = 'C' THEN … ELSE FALSE END THEN 1 END AS v … WHERE x.v = 1` sends the arm's
  `kind = 'C' AND n = 1`, and the service finds nothing where Calcite fails. Beside a never-read arm whose cast the service is never sent, no
  text is written, and the column is Calcite's and fails as it does. A filter beneath that the declaration makes
  true is deleted before a filter above it is read: `SELECT x."id" FROM (SELECT … WHERE kind <> 'C' OR CAST(body AS
  INTEGER) > 0) AS x WHERE kind = 'C'` (dm11), and the same with the `OR`'s operands swapped (dm12), answer no rows
  with no request where Calcite fails on `"abc"`, in the host Chapter 21 describes and on main alike, when the deletion
  reached the plan. Since 2026-11-15 a deletion is the text's alone: the plan keeps the conjunct. Where it
  stays in Calcite it fails as Calcite does: `NOT (CAST(body AS INTEGER) = 1 AND kind = 'C')` with `kind` declared
  `A` or `B` sends no `WHERE` and raises on `"abc"` in both hosts, where `main` answered. Where the service takes it, it
  is sent if the facts graph reads it coarsely, as it does a number's `RETURNING`, and the service answers it; measured
  with `kind` declared `A` or `B`, `n` `"1"` or `"2"`, `m` declared nothing and one document of kind `A` holding an `m`
  of `"abc"` and an `n` of `"1"`, under both targets: `NOT (JSON_VALUE(c."DOC", '$.m' RETURNING INTEGER) = 1 AND
  kind = 'C')` (d3), `(… RETURNING INTEGER) = 1 OR kind <> 'C'` (d1), the same through `RETURNING DOUBLE` (d5), the
  same beside `n = '1'` (d11), and `(… RETURNING INTEGER) = 1 OR kind IS NOT NULL` (d12) are each sent, and each keeps
  that document, where Calcite fails on its `m`. Read exactly, as `RETURNING BOOLEAN` is, it sits in the converted
  filter, whose text drops it, and nothing evaluates it: `(… RETURNING BOOLEAN) = TRUE OR kind <> 'C'` beside the
  partition key's equality sends that equality alone. A `DELETE` asking either beside its key deletes such a document.
  The projected condition above answers where Calcite fails too. Asking `never raises` of the conjunct before deleting
  it covers each one deleted.
- **A lowering removes a raise Calcite would make, on documents its siblings exclude and, onto a declared integer
  form, on any document** — *small, an answer where Calcite fails.* A
  comparison lowered onto its stored form under `Siblings` no longer evaluates what raised, on documents the siblings
  exclude, where Calcite evaluates every conjunct. A numeric cast lowered onto a declared integer form whose language
  holds values past the cast's type loses its raise on the documents the siblings keep too, or with no sibling: over
  `"code": {"type": "string", "pattern": "^(0|[1-9][0-9]*)$"}` and a stored `"99999999999"`,
  `CAST(JSON_VALUE(c."DOC", '$.code') AS INTEGER) = 5` is sent as `WHERE (c.code = @p0)` and answers the document
  holding `"5"`, the same beside `kind = 'A'`, which keeps the document holding `"99999999999"`, answers no rows after a
  request, and `<> 5` beside it answers that document among its rows, where Calcite, and the same statements with
  nothing declared, fail with a `NumberFormatException` (measured on both emulators under both targets' plans; `main`
  the same, `TryLowerNumber` lowering onto `CosmosNumericForms.IntegerUnpadded`). The lowered form is the planning
  form, so it is in a node Calcite reads: through the README's connection, `CAST(JSON_VALUE(c."DOC", '$.code') AS
  INTEGER) = 5` in a subquery under `JSON_VALUE(x."DOC", '$.k') <> 'Z' AND NOT (JSON_VALUE(x."DOC", '$.code') = '5')`
  and a third filter is lowered to `code = '5'`, which `FILTER_MERGE` puts beside the `NOT`, and Calcite's simplifier
  makes its own empty `Values`: no rows and no request, where Calcite fails on the stored `"99999999999"`; the host
  Chapter 21 describes answers alike with `sends=[nothing]` (measured on both emulators under both targets). Through
  that connection a side whose lowered condition Calcite's reduce reads as false is an empty `Values` the host's
  prune-empty rules read: `CAST(code AS INTEGER) = 5 AND NOT (code = '5' OR CAST(m AS INTEGER) = 1)` over a `code`
  declared unpadded digits, beside `CAST(body AS INTEGER) = 7` on the other side, answers an inner join either way, a
  `LEFT JOIN` keeping it, a `RIGHT JOIN` and an `INTERSECT` either way with no rows and no request, and a `COUNT` over
  the `INTERSECT` with 0, declared, where that connection's Calcite fails on `"abc"`; undeclared each fails as it does
  (`main` alike; *Through a connection, a filter above the half sent is reduced with what that half holds*). The split
  reads the condition as written, not a lowering, to decide what it keeps in Calcite; but where the lowered conjunct is
  sent whole and Calcite's simplification of the whole condition absorbs a sibling into it, it keeps nothing:
  `CAST(code AS INTEGER) = 5 AND (CAST(code AS INTEGER) = 5 OR CAST(body AS INTEGER) = 1)` over that `code` sends
  `WHERE (c.code = @p0)` and answers the documents holding `"5"`, where Calcite fails on the stored `"99999999999"`
  (hlw2, measured on both emulators under both targets). Asking `never raises` of the
  comparison before lowering it covers both; bounding the form's length to the cast's range covers the second.
- **A flattened `CASE` decides its arm's raise in C#** — *small, an answer where Calcite fails; left for a change of
  its own after "fail like Calcite".*
  `CosmosFactRewriter.IsSafe` (`Metadata/CosmosFactRewriter.cs`) decides by operator name that a lowered arm cannot raise, before
  `TryFlattenCase` writes `p AND q`. It passes any comparison of an input reference, an ordering of an `ANY` column
  among them, which raises across types (`Calcite.RawNullIsSqlNull`): a hole that predates "fail like Calcite", where
  flattening adds a raise Calcite would not make. It refuses every cast, a cast to `DOUBLE` over declared numbers among
  them. The lowered arm is a predicate the rewriter builds after the oracle answers, not a term the reduce's node
  holds, so the swap gives it a term of its own in a gated node opened beneath `D0`, as the reduce's and the never-read
  arm's are (`StatementTerms.Gated`), that runs `Reduction`'s unassumed stage, `Answer` then `Saturate(raises)`, and
  reads `never raises` of it there. It moves `CASE` plans both ways. It is the one decision about a raise left in C#.
- **A strict comparison's other operands move under a `CASE`'s guard** — *small, an empty answer with no request where
  Calcite fails.* `TryLiftStrictCase` (`Metadata/CosmosFactRewriter.cs`) writes `p AND CASE WHEN p THEN … ELSE FALSE
  END`, so a strict operator's other operand is evaluated only where `p` holds, where Calcite evaluates it on every row.
  Over a string `body` holding `"abc"` and a `kind` never `C`, Calcite in process fails, measured on both emulators, on
  `WHERE CAST(body AS INTEGER) + CASE WHEN kind = 'C' THEN 1 END > 0`, alone or beside
  `NOT (CAST(body AS INTEGER) = 1 AND kind = 'C')`; a projected one-armed `CASE` compared with, or added to, a cast
  above (`WHERE CAST(x.b AS INTEGER) = x.v`, `CAST(x.b AS INTEGER) + x.v > 0`); and with the cast projected too
  (`CAST(body AS INTEGER) + CASE … END AS v … WHERE x.v > 0`, `x.w + x.v > 0`, `x.w <> x.v`, a simple `CASE`, a
  `WHERE` beneath, a `DISTINCT` and a `COUNT` over it). The lift's `p` is contradicted, so the split reduces it and
  the lifted `CASE` reads no row (*A residual beside a contradicted split loses its raise*), and
  each answers no rows with no request. Where `p` is not contradicted the lift still skips the operand on the rows `p`
  excludes, an answer where Calcite fails. The fix is the lift asking `never raises` of the operands it moves under the
  guard, in the facts graph, and keeping the comparison as written where one may.
- **A finer gate on a never-read arm** — *small, precision.* The gate reads the raise of the whole WHERE as written,
  and in a projection of every predicate of the projected expression; the `CASE`'s own raise, where its `FALSE` cannot
  decide the conjunct or let the simplifier drop a sibling, would keep more arms. A projected condition is answered in
  the text sent alone, where nothing carries it further, so its gate could be the condition's own raise.
- **A projected arm the text answers `FALSE` keeps its value** — *small, precision.* The text sent keeps a `CASE` arm
  whose condition it answers `FALSE`, value and all, where the plan's simplifier used to drop it, so a value the service
  is never sent, a cast of text to `INTEGER` among them, keeps the column in Calcite: `CASE WHEN kind = 'C' THEN
  CAST(body AS INTEGER) ELSE 0 END`, computed in Calcite from the properties sent. Dropping, in the text, an arm it
  answers `FALSE` is exact; it would send it again. A condition such an arm decides is answered whole since the facts
  graph reads a `FALSE` held true as no row: `CASE WHEN kind = 'A' AND CASE WHEN kind = 'C' THEN CAST(n AS INTEGER) = 1
  ELSE FALSE END THEN 1 ELSE 0 END` over an `n` whose text parses is sent as `@p0` bound to `false`.
- **A filter over a window the declaration contradicts reads the container** — *small, precision.* A window binds
  nothing (`CosmosImplementor.TryBindOutput`), so a filter over one is never pushed: `WHERE x.k = 'C'` over
  `ROW_NUMBER() OVER (ORDER BY CAST(body AS INTEGER))` or `SUM(CAST(body AS INTEGER)) OVER ()`, with `kind` never `C`,
  computes the window in Calcite over every document, and fails where Calcite does; with nothing to fail it reads the
  container all the same. Where Calcite moves the filter beneath the window, the request beneath is asked as any is.
- **An empty side's sibling** — *small, precision; a request where there was none.* A side whose request keeps
  nothing is not sent, but nothing in the plan stands for an empty answer, so the host reads the other side of a join,
  set operation or lateral beside it as it would over the service's empty answer, one request, and fails where that
  side fails; a semi-join does where the subquery is that side, but for a lookup join's (*A filter above a lookup
  join*), and where the outer side is, planned as its undeclared twin, the subquery read first, which fails where
  Calcite's own semi-join answers no rows (*A semi-join over an outer side that keeps nothing reads its subquery
  first*). Where the host prunes empty inputs, as the connection
  the README opens does, an empty `Values` once had that side answered at once with no request, even where nothing in
  it could fail. An adapter rule that prunes such a sibling only where the facts graph says the side keeps nothing and
  nothing in the other can fail, every expression it evaluates asked `never raises` in a gated node, would take the
  request back. Not built.
- **A semi-join over an outer side that keeps nothing reads its subquery first** — *medium, a failure where Calcite
  answers no rows; plain pushdown's, with a declaration or without one, and with one new: `main` answered no rows.*
  Through the connection the README opens, `SELECT c."id" FROM … AS c WHERE kind = 'C' AND c."id" IN (SELECT d."id"
  FROM … AS d WHERE CAST(body AS INTEGER) = 1)`, `kind` never `C` (sj2), a correlated `EXISTS` (j3) and an `IN` over a
  cast in the subquery's select list (j6) are a lookup join with the subquery as its build side, read first, its probes
  into the outer side not sent, and fail on `"abc"` as the undeclared twin does
  (`CosmosConnectionEmptySideTests.ASemiJoinOverAnEmptiedOuterSideFailsAsItsUndeclaredTwinDoes`). Calcite's own plan
  through that connection, with no rule of the adapter's, is a hash semi-join that reads the empty outer side first
  and never opens the subquery (CALCITE-2909), and answers no rows, as `main` did over the reduce's empty outer side,
  each run in process through that connection. The lookup join is chosen by cost. So does an uncorrelated `EXISTS`
  whose subquery keeps nothing, beside an outer condition that can fail (`… WHERE CAST(body AS INTEGER) = 1 AND
  EXISTS (SELECT 1 FROM … WHERE kind = 'C')`, ex4): the host's nested loop reads the outer side first and fails on `"abc"`, declared and not,
  where Calcite's own plan answers no rows, and where `main`'s empty relation had the host prune the join, measured
  through that connection in process. The fix wants the lookup join offered for a semi-join only where nothing in
  the build side it reads first may raise, asked of the facts graph, or the probe side read first where it sends
  nothing, and a join beside a side that keeps nothing reading that side first, left for a change of its own after
  "fail like Calcite". An anti-join over such an outer side (j4, j5, j8) answers no rows as
  Calcite does through that connection, both a left merge join reading the sorted outer side first, and in the host
  Chapter 21 describes j4 and j8 fail with a declaration and without: recorded before as a divergence, it is none.
- ~~**A side emptied over a filter beneath answers a join beside it**~~ — *done, 2026-11-15: a converted filter holds
  the condition as planned, its rendering form only in the text sent, so the merge reads no `FALSE`.* Was *medium, an
  empty answer with no request where Calcite fails; older, main the same.* Through the connection the README opens, a join side whose filter is written
  over a subquery's filter, where the declaration rules the upper filter out (h1, h3 to h7, h9, h12, h14, h15, h17,
  h18, h20, h22, h23, h26, h27) or makes part of it true (x1, x2), answers the whole join with no rows and no request
  where Calcite fails on the other side's cast. `CosmosFilterRule` offers a `CosmosFilter` holding the condition as
  the rewrite answers it, `FALSE` or what the deletion left; Calcite's `FILTER_MERGE`, which matches a filter of any
  convention, merges it with the filter beneath, its simplifier reads the merge as `FALSE`, and the prune-empty rules
  read the empty `Values` that leaves and answer the join without reading its other side. The reduce's own
  `CosmosNoRows` is not what is pruned, and its gate on the filters beneath never sees the merge. The fix is the
  converted filter holding the condition as the query wrote it, rewritten only where the text is made, as a
  projection's is (`DESIGN.md`, *Rendered, never planned*); it moves every plan that prints a `CosmosFilter`'s
  condition, and is its own change. Until then docs/14.2 and Chapter 23 record it.
- ~~**A filter stacked three deep over a projected column does not finish planning**~~ — *done, 2026-11-15.* Through
  the connection the README opens, ff3mid — three filters, the cast in the middle one — did not finish planning, over a
  container that declares nothing and, once the empty relation went, over a declared one. It plans, each, now that the
  reduce's walk of the filters beneath is gone: in some 25 seconds undeclared on a Debug build, beside some 4 declared,
  which is precision to come back to (*A stack of filters plans slowly through the connection, or not at all*)
  (`CosmosConnectionPlanningTests.AStackOfThreeFiltersPlans`).
- **A stack of filters plans slowly through the connection, or not at all** — *small, cost and an unplanned statement;
  older than "fail like Calcite", the same on `main`, and left for a change of its own.* ff3mid over a container that
  declares nothing takes some 25 seconds to plan through the connection the README opens on a Debug build. Another
  stack of three over a container that declares nothing has not finished planning there, on the branch or on `main`,
  after 120 seconds offline, and after ten minutes against an emulator at 9.6 GB and growing, a cancel not answered
  within 45 seconds: `SELECT y."id" FROM (SELECT x."id", x."DOC", x.k FROM (SELECT c."id", c."DOC",
  JSON_VALUE(c."DOC", '$.kind') AS k FROM "items" AS c WHERE (NOT ((JSON_VALUE(c."DOC", '$.num' RETURNING DOUBLE) = 1.5
  OR JSON_VALUE(c."DOC", '$.flag') = 'true')))) AS x WHERE x.k <> 'Z' AND JSON_VALUE(x."DOC", '$.body') = 'abc') AS y
  WHERE (JSON_VALUE(y."DOC", '$.tags[0]') = 'x' OR (JSON_VALUE(y."DOC", '$.flag' RETURNING BOOLEAN) = FALSE AND
  CAST(JSON_VALUE(y."DOC", '$.n') AS DOUBLE) > 101)) AND JSON_VALUE(y."DOC", '$.opt') = 'C'`. Declared, it plans in 10
  to 14 seconds; its outer filter alone plans in 10; Calcite with the adapter's rules left out answers it at once. Not
  traced; the split, `FILTER_MERGE` and the residual the split leaves trying their combinations is the suspicion. The
  fix is the split terminating under `FILTER_MERGE`: not splitting a filter whose input is a logical filter the merge
  folds into it, or a merge of a residual with its own half sent giving the original filter's digest. Measured offline
  through that connection: a stack of four filters, each holding a pair such as
  `code = '5' AND (CAST(code AS INTEGER) = 5 OR kind = 'A')` (deep3), plans in 120 seconds undeclared, where `main`
  had not planned it after ten minutes; with a fifth (deep4) it plans in 113 seconds declared, and passes 600 undeclared,
  `main` passing 600 both ways. Three nested sub-queries each holding a `WHERE` over a traversal, over a container that
  declares nothing, take more than 300 split and correlate productions there, on `main` too: `SELECT y."id", y.t, y.s,
  z.r FROM (SELECT x."id", x."DOC", x.t, v.s FROM (SELECT c."id", c."DOC", u.t FROM items AS c, UNNEST(tags) AS u(t)
  WHERE u.t = '1' AND (u.t = '2' OR CAST(body AS INTEGER) = 7)) AS x, UNNEST(x.xs) AS v(s) WHERE CAST(x.body AS
  INTEGER) = 7 AND v.s = '1') AS y, UNNEST(y.tags) AS z(r) WHERE y.kind = 'A' AND CAST(z.r AS INTEGER) = 1`, each array
  read through `JSON_QUERY` and each property through `JSON_VALUE` (twf2p2p1). Measured offline under Azure's plan, one
  planning takes 323, the split's 139 and the correlate rule's 184, where `main`'s split and Calcite's `FILTER_CORRELATE`
  take 803, 699 and 104; declared, 27 against 36.
- **Nested traversals each holding a conjunct of the document beside an `OR` of the element and the document plan
  more slowly through the connection than on `main`** — *small, a cost; new in "fail like Calcite", and left for a
  change of its own.* Through the connection the README opens, eight traversals each of the sub-query beneath, each
  with its own `x.id <> 'z' AND (u.t = '1' OR m =
  'q')` (dx08), plan in 4.2 to 4.5 seconds, declared or not, where `main` plans them in 2.5 to 2.7; with four (dx04),
  0.34 to 0.37 seconds against 0.23 to 0.30. In one planning of dx08 the correlate rule makes 1,225 productions where
  `main`'s `FILTER_CORRELATE` makes 168, the split 407 where `main`'s makes 637, and all rules 22,595 against 16,966; of
  dx04, 107 against 20, 30 against 71, and 2,751 against 2,326. Measured offline under Azure's plan, each planning
  timed alone once the process is warm.
- **A filter above a lookup join** — *medium, an empty answer where Calcite fails; left for a change of its own after
  "fail like Calcite".* `CosmosLookupJoin`
  fetches the probe side's documents by the build side's keys, and a filter the query wrote over the probe side above
  the join (a conjunct beside an `IN`, which Calcite's subquery removal leaves above the join it makes) is evaluated
  only on the documents fetched. Calcite pushes it beneath its own join and evaluates it on every document. Declared,
  `CAST(body AS INTEGER) = 1` is kept from the service, so reading every document costs more than fetching by keys,
  and the lookup join is chosen: `SELECT d."id" FROM … AS d WHERE CAST(body AS INTEGER) = 1 AND d."id" IN (SELECT
  c."id" FROM … AS c WHERE c."id" = 'zz')` answers no rows after one request where the undeclared twin fails on
  `"abc"`; with `kind = 'C'`, which the declaration contradicts, in the subquery (sj1), the build side's request is
  not sent and the answer is no rows with no request. The declaration does not decide it: the cost of the shared build
  side cancels between the two plans
  (`CosmosConnectionEmptySideTests.ASemiJoinOverAnEmptiedSubqueryAnswersAsOneWithNothingReduced`); main answers the
  same, an empty `Values` and no request. Over a container the service counts at 3 to 11 documents the undeclared
  twin is planned so too, and answers no rows. The fix wants the lookup join offered only where nothing above it that reads
  the probe side may raise, asked of the facts graph, or such a filter kept beneath the probe side, which reads every
  document and fails as Calcite does.
- **Calcite's own join never matches a `FLOAT` or `DOUBLE` `-0.0` key with `0.0`, and the lookup join matches it as
  `=` does** — *small, a row Calcite's own join does not answer, in a left join in place of its unmatched one;
  recorded, not planned.* Calcite's equi-join in process, a hash join for the lookup join's own shape and a merge join
  between two in-process tables, never matches `-0.0` with `0.0`, alone or beside one
  (`CosmosLookupJoinTests.ANegativeZeroKeyMatchesAStoredZeroWhereCalcitesOwnJoinDoesNot`,
  `Calcite.AnEquiJoinMatchesKeysAsEquality`), where `=` matches them. `CosmosLookup.Normalize` compares a key as `=`
  compares it after Calcite's cast to the join's comparison type, so where the restriction is taken, a `FLOAT` or
  `DOUBLE` key over a path declared a number within 2^53 of zero, a small side's `-0.0` is joined to the documents
  holding `0`, which Calcite's own join leaves unmatched. The service reads a stored `-0` or `-0.0` back as `0`
  (`Service.IntegralNumbersReadBackAsHeld`). A `REAL` key over a path that may hold a number, whose column reads a
  negative number too small for a float as `-0.0`, is never restricted, so its join is Calcite's own
  (`CosmosLookupJoinTests.ARealKeyIsJoinedAsCalcitesOwnJoinJoinsIt`). Following Calcite's joins would answer by the
  plan Calcite chose rather than by the condition the query wrote.
- **Calcite's merge join over a computed text key can lose a pair** — *not here to fix: the join is the runtime's that
  runs Calcite's plan.* `ON REVERSE(JSON_VALUE(a."DOC", '$.name')) = JSON_VALUE(b."DOC", '$.name')` over two containers of
  names holding `ı` (U+0131), `ſ` (U+017F) and `é` loses the pairs of those three planned in process, and finds them
  planned as a lookup join; the sort beneath the merge and the merge seem to order them differently. So a difference
  between a pushed join and the in-process one the tests compare it with is worked by hand before it is read as the
  adapter's.
- **A selected result no JSON number holds fails the statement** — *small, a failure where Calcite answers; decided with the
  columns, once value positions are in the graph.* An infinity or a NaN is a number to the service's `WHERE` and is no
  JSON, so a column that computes one is a 400 for the whole statement, and Calcite answers it: on the emulator `n * 1E10`
  and `EXP(n)` past a double's range, `n / 1E-300`, `1E0 / n` and `COT(n)` over a zero, and `POWER(n, 2E0)`, beside the
  calls outside their domain (`Service.OutOfDomainArithmeticFailsTheStatement`). In a filter each is right.
- **A computed `-0.0` comes back as `0`** — *small, the sign of a zero; decided by the runs that measure arithmetic and
  the groupings, the crossing's `PR 6` and `PR 12`.* JSON holds no negative zero the service keeps, so
  `x * 0.0E0` over a negative `x`, or `CEIL` of a number between -1 and 0, is -0.0 in Calcite and `0` where the service
  computes it. Selected, the column is `0`; `COUNT(DISTINCT x * 0.0E0)`, `GROUP BY` and `ORDER BY` over it read one value
  where Calcite's read two; and a cast of it to text is `0E0` where Calcite's is `-0E0`. A comparison reads the two zeros
  as equal on both sides.
- **The lookup join answers where Calcite's own join fails on a document no key fetches** — *medium, an answer where
  Calcite fails, older than the key match; left for a change of its own after "fail like Calcite", with "A filter above
  a lookup join".* `CosmosLookupJoin` reads only the documents its keys fetch, where Calcite's own join reads every
  document the probe side keeps. A typed column the probe side reads, its key or any column it projects, fails in
  Calcite on a document holding a fraction or a number outside an integer type's range
  (`Calcite.ColumnReadsWholeNumbersAsItsType`, `Calcite.ReturningAsserts`), so where no key fetches that document,
  Calcite's own join fails and the lookup join answers. Measured on the emulator, each statement planned with the lookup
  join and again with its rule excluded: `VALUES` keys `BIGINT` 7 and 8 joined to `JSON_VALUE(c."DOC", '$.n' RETURNING
  BIGINT)` over documents holding 7 and 1.5 answer the row for 7, and as a left join the row for 8 unmatched beside it,
  where Calcite fails on 1.5; an `INTEGER` key over a document holding 2147483648, a `SMALLINT` one over 70000, a
  `TINYINT` one over 300 and a `BIGINT` one over 1e20 answer where Calcite fails on the range, as do a second
  container's `BIGINT` key over 7.5 and an `INTEGER` key cast to `BIGINT` over 2.5; and a lookup by `id` projecting
  `JSON_VALUE(c."DOC", '$.price' RETURNING INTEGER)`, over a document no key names holding 1.5, answers where Calcite
  fails, as does a `BIGINT` key beside a price of 3000000000. `main` answers each the same. The fix wants the lookup
  join offered only where nothing the probe side reads can fail on a document its declaration admits, asked of the facts
  graph, or such a probe side read whole, which fails as Calcite does: the fix "A filter above a lookup join" wants.
  The rendering graph decides the restriction now, and so narrows it. A key it declines is joined by Calcite's own
  join, which fails as Calcite does: over a path that may hold a number, a `REAL` key, a `DOUBLE`, `FLOAT` or `BIGINT`
  one where the number may lie past 2^53, and a `TINYINT` one where the path is not declared an integer or a number
  whose `minimum` is 0 or more; so the cases above whose key is a `BIGINT` or a `TINYINT` over an undeclared path now
  fail as Calcite does. A key it takes over a path its column may fail on still answers where Calcite fails, the graph
  setting the failure aside as it does a filter's: an `INTEGER` or `SMALLINT` key over an undeclared path, a `BIGINT`
  one over a path declared a number within 2^53 of zero, which may hold `1.5`
  (`CosmosLookupJoinRuleTests.ABigintKeyOverAPathThatMayHoldAFractionIsRestricted`), a typed key over a path declared
  another kind, a string or a boolean for a number key and a number for a `BOOLEAN` one, whose column fails on every
  value the path holds (`CosmosLookupJoinRuleTests.TheRestrictionIsTakenWhereTheRenderingGraphProvesIt`), and any key
  beside a projected column that may fail.
- **How a `DECIMAL` lookup key is sent is decided beside how a statement's decimal parameter is** — *small, a bridge
  until a statement's parameter is converted by its SQL type.* `CosmosLookup.Sent` sends a decimal key by
  `CosmosRexLiterals.TryGetExactNumberValue`, as `CosmosQueries.Value` sends a decimal parameter, and adds the key's
  double where that conversion has no exact answer, which the join's comparison of every fetched key makes safe. One
  place should decide how a value of a type is sent: once a statement's parameter is converted by its SQL type, `Sent`
  should call that conversion and keep only its double.
- **A comparison of two paths, a call, and a parameter over a cast of a raw value read as "may raise"** — *small,
  precision.* No atom reads them, or `RaisesOver` counts the cast's every column, so a statement whose WHERE holds one
  is sent. Finer rules where rows exist. A `COALESCE` is a call too: `COALESCE(c."id", 'none') IS NULL` and its kin
  (partitions 1138, 1140, 1210, 1589, 2691, 2693 and 2723 of the plan digests) stay in Calcite unrendered and read the
  container, where main reduced them by Calcite's reading of the type, as do, against Azure, five `LIKE`s over `id` the
  rendering graph sends no form of there (637, 1471, 1580, 2208, 2673), and against the emulator one of them (1580)
  and four orderings of `id` it keeps in process (1143, 1868, 2274, 2523): no statement holds them for the facts graph
  to ask, so a reading of `COALESCE` there decides nothing until one renders.
- **A select list's cast beneath a sort or a limit is computed above them** — *medium, an empty answer where Calcite
  fails; older, main the same.* `SELECT y."id", y.w FROM (SELECT x."id", x.k, x.w FROM (SELECT c."id", kind AS k,
  CAST(body AS INTEGER) AS w FROM … ORDER BY c."id" FETCH FIRST 5 ROWS ONLY) AS x WHERE x.k IN ('A', 'B')) AS y WHERE
  y.k = 'C'` (sf3w) computes the cast in the projection above the filters, where Calcite computes it beneath the sort
  for every document; the filters keep nothing, so the cast is never evaluated, and the query answers no rows, after
  one request, where Calcite fails on `"abc"`. Measured in the host Chapter 21 describes, declared or not.
  The fix is the projection split keeping such a residual where Calcite evaluates it, beneath the sort, the limit and
  any filter above, where the facts graph cannot say it never raises; it moves plans, so it is a pull request of its
  own. `docs/14` (14.2) and Chapter 23 record it.
- **A filter on a `DISTINCT`'s keys over a cast the `DISTINCT` computes** — *small, an empty answer where Calcite
  fails; older, main the same.* `SELECT y.k FROM (SELECT x.k FROM (SELECT DISTINCT kind AS k, CAST(body AS INTEGER) AS
  w FROM … AS c) AS x WHERE x.k IS NOT NULL) AS y WHERE y.k IS NULL` (dk1): the plan moves the filters beneath the
  `DISTINCT`, into the request, which keeps nothing, and the cast the `DISTINCT` computes above reads no row, where
  Calcite keeps the filter above and casts every document. Which side the filter takes is chosen by cost. The fix is
  the move asking `never raises` of what the grouping computes over the rows it would no longer read.
- **A conjunct moved beneath a correlate whose other side computes a cast** — *small, an empty answer or rows where
  Calcite fails; older, `main` the same.* Measured offline in the host Chapter 21 describes, declared and not, under
  both targets' plans, against that host's Calcite with no filter-correlate transposition: `kind = 'C' AND (SELECT
  MAX(CAST(u.t AS INTEGER)) FROM UNNEST(…) AS u(t)) > 0` (e4) answers no rows, with no request declared and after one
  with nothing declared, where that Calcite fails on an element `"x"`; and over an `UNNEST`, `kind = 'A' AND CASE WHEN
  kind = 'A' THEN TRUE ELSE CAST(u.t AS INTEGER) = 1 END` answers rows. Against the same
  Calcite with `FILTER_CORRELATE` each agrees: the conjunct of the document goes beneath the correlate as that rule
  moves it, and the cast the other side computes reads only the rows it keeps. On this branch, `CAST(u.t AS INTEGER) >
  0 AND kind IS NULL AND kind = 'A'` (u3b) answers no rows with no request, declared and not: Calcite's simplification
  of the whole keeps the cast, which can fail, and does not read it as false, so both conjuncts of the document go
  beneath the correlate, where its builder writes them as an empty relation, as with `FILTER_CORRELATE`. The fix, as
  dk1's, is the move asking `never raises` of what the other side computes over the rows it would no longer read.
- ~~**A `LIKE` over a raw reader reads as "may raise" in the facts graph**~~ — *done, 2026-11-15.* The two rules that
  give a raw column's reading its rows in `readerrows` are the readings vocabulary's, so the facts graph reads a `LIKE`
  over the raw `id` as the rendering graph does, and `status = 'deleted' AND c."id" LIKE 'a%'` sends nothing
  (`CosmosDeclaredFactPlanningTests.ALikeOverTheIdBesideAContradictionSendsNothing`).
- **A weaker form sent beside a contradicted conjunct keeps the request** — *small, precision.* Where the service cannot
  take a conjunct exactly the adapter sends a weaker form of it, written over the path's raw accessor, which the facts
  graph reads as a raw comparison and so as one that may raise across types, though Calcite never evaluates it; beside
  a conjunct the declaration contradicts, the statement is sent, and the service finds nothing (ff3mid through the
  connection the README opens). The service answers no document wherever a conjunct that raises nowhere keeps none,
  whatever its siblings: gating each conjunct apart, and asking whether those that raise nowhere keep nothing together,
  would leave such a request out. It asks less than the `WHERE` raising nowhere, which is the question as decided, so
  it is left for a change of its own after "fail like Calcite".
- **A pushed scalar aggregate over a `WHERE` that keeps nothing is sent** — *small, precision; a request where there
  could be none.* An aggregate with no `GROUP BY` answers one row over no document, so its statement is sent with
  `WHERE false` (`CosmosImplementor.SendsNothing`). Answering it with that row without asking needs the row the service
  answers measured per aggregate, on the emulator and on Azure: `COUNT`'s 0, and what `SUM`, `AVG`, `MIN` and `MAX` answer
  over nothing. The service's `SUM` over nothing is 0 on both emulators; Azure's is not measured, and a `$SUM0` with no
  grouping would rest on it were one ever pushed bare, which no rule writes: the reduction of `SUM` reads its `$SUM0`
  only where the count beside it is not 0.
- ~~**A pushed `SUM` over no document answers 0**~~ — *done, 2026-11-16: a `SUM` with no grouping is pushed only as
  Calcite's reduction of it, `$SUM0` beside `COUNT(*)` and the `CASE` above in Calcite.* Was *a wrong answer; older,
  `main` the same, and with "decide at the request" reachable from a `WHERE` the declaration rules out, which the
  empty relation had answered.* `SELECT SUM(c."_ts") … WHERE c."id" = 'zz'` answered 0 where Calcite answers `NULL`, a
  `COALESCE`, a `+ 1` and a `HAVING` over it read that 0, and an `AVG(c."_ts")`, reduced to the sum over the count,
  divided by zero (`CosmosDifferentialTests.ASumOverNoDocumentIsNull`,
  `CosmosDeclaredFactPlanningTests.AScalarSumIsSentBesideItsCount`).
- **A clause above a WHERE the declaration rules out reads nothing of its rows** — *small, precision; the plan alone.*
  The aggregate, sort, projection and lookup join rules read what the rows hold from the filter's node assuming every
  conjunct (`CosmosRowFacts.For`), which a `WHERE` the declaration rules out leaves holding nothing (the contradiction's
  tables), so whatever those rules push only on what the rows hold is computed in Calcite over a statement that sends
  nothing, where without a declaration, or beside a `WHERE` it admits, it is pushed. Measured in both hosts under both
  targets, with `kind` declared `A` or `B` and `kind = 'C'` in the `WHERE`: a select list's `UPPER(body)`,
  `LOWER(body)`, `CHAR_LENGTH(body)` or `body || 'x'` beside `body = 'abc'`, the same `UPPER` beneath a grouping or a
  `DISTINCT` of it, and, against `kind = 'A'` alone, a `CASE` over `n` declared `"1"` or `"2"`; a `GROUP BY kind`
  with its `COUNT(*)` and a `DISTINCT kind`; `MIN(kind)` and an `ORDER BY kind`; and, under `Azure`, `MIN(c."id")`,
  `MAX(c."id")` and an `ORDER BY c."id"`, which under `Emulator` are Calcite's whatever is declared
  (`CosmosDeclaredFactPlanningTests.AClauseAboveAWhereTheDeclarationRulesOutIsCalcites` pins the select list's `UPPER`,
  the `GROUP BY` with its `COUNT(*)`, `MIN(kind)`, `MAX(c."id")` and two `ORDER BY`s). The split's `IsApplied` counts
  a weakening applied in a contradicted scope, which drops it from the half pushed, the same on `main`. The planner's
  row estimate and cost read the same node: `CosmosRelMetadataQuery.getRowCount` and `CosmosFilter`'s estimate and cost
  ask `CosmosPartitionKeyExtractor.Pinned` under `Kept`, which pins nothing where that node is contradictory, so a
  filter pinning `id` and the partition key beside a conjunct the declaration rules out is costed at Calcite's default
  selectivity with no partition's discount, where undeclared it is costed as one row in one partition; no plan was found
  that this moves. Admission stops at such a `WHERE` too: `CosmosStatementScope`'s rounds end at a stratum that keeps
  nothing, so a conjunct the rendering admits only from what a sibling establishes stays in Calcite beside a sibling the
  declaration rules out. `kind = 'C' AND UPPER(body) = 'ABC' AND body = 'abc'`, with `kind` declared `A` or `B` and
  `body` not declared, keeps the `UPPER` in a Calcite filter over a statement that sends nothing, where with
  `kind = 'A'`, or with nothing declared, the `WHERE` is sent whole, in the host Chapter 21 describes and through the
  connection the README opens (`AConjunctAdmittedBesideASiblingStaysInCalciteBesideAKindRuledOut`, in
  `CosmosDeclaredFactPlanningTests` and `CosmosConnectionPlanningTests`). Planned in both, `body = 'abc'` with the
  `UPPER` or a `CHAR_LENGTH` beside it does the same where an `enum` of `body` rules `'abc'` out, and is sent whole
  where it lists the literal. The answers are the same; `EXPLAIN` shows a plan the declaration may change. The fix is
  those rules, the row estimate, the cost, and the admission rounds after a stratum that keeps nothing, reading the rows
  under a licence that does not assume a `WHERE` the declaration rules out, a licence in the facts graph, left for a
  change of its own after "fail like Calcite".
- ~~**A filter on a lateral's column moved into its left side empties it**~~ — *done, 2026-11-16, with the split
  above a correlate (below).* Was *an empty answer where Calcite fails; older, `main` the same.* In the host Chapter 21
  describes, a run over a lateral or a scalar sub-query naming kinds its left side does not keep, `(CAST(y.rb AS
  INTEGER) = 1 AND y.k = 'C') OR (CAST(y.rb AS INTEGER) = 2 AND y.k = 'D')` over a lateral whose left side keeps `k IN
  ('A', 'B')` (pc1, and pc4 with the run above another filter), or the run on `'B'` and `'C'` over a left side keeping
  `k = 'A'` (pc2 over a lateral, pc5 over a scalar sub-query), was split above the correlate, which counted as reaching
  the service, and its weaker form, `k IN ('C', 'D')` or `k IN ('B', 'C')`, moved into the left side beside what that
  side keeps, whose request then kept nothing, so the cast the correlate computes read no row where Calcite in process
  evaluates it on every document and fails: declared with no request, undeclared after one that found nothing. The
  split no longer fires there, and each fails as Calcite does, declared and not, measured on the emulator under both
  targets' plans (`CosmosDeclaredFactPlanningTests.EachShapeIsPlainPushdown`, and
  `ARunOverACorrelateSendsNoFormOfItsCondition` for the statements sent). gb6, recorded beside them from a run in
  process, fails as Calcite does against a service, before and since. A run that reads only the left side's columns is
  not this entry's: in a statement that takes the transposition, the correlate rule moves it into the left side, where
  the split takes it (u3, under *A residual beside a contradicted split loses its raise*).
- ~~**A split above a filter Calcite keeps pushes the service's form into Calcite**~~ — *done, 2026-11-16: the split
  fires only on a logical filter over an input that can be a Cosmos statement (`CosmosFilterSplitRule.Reaches`): this
  container's scan, a projection over one, a filter `CosmosFilterRule` converts over one, or a traversal
  `CosmosUnnestRule` converts over one.* Was *a failure where Calcite answers; with a path nothing declares, older,
  `main` the same.* In a host that does not merge filters, a text equality over a subquery's cast of the text to
  `INTEGER` (`… FROM (SELECT … WHERE CAST(body AS INTEGER) = 1) AS x WHERE JSON_VALUE(x."DOC", '$.n') = '1'`, ff3 and
  its kin) was split above the cast, its weaker form in a filter Calcite evaluates, and failed with "cannot translate
  call IS_NUMBER" (`CosmosDeclaredFactPlanningTests.AFilterOverOneCalciteKeepsIsNotSplit`). So did one over a lateral,
  an `UNNEST`, a `LEFT JOIN LATERAL` or a scalar sub-query beside or over such a cast, while any member of the input
  that was no filter counted as reaching: the correlate moved the half pushed into its left side, beside the cast
  (`AFilterOverACorrelateOverOneCalciteKeepsIsNotSplit`). Through a connection that merges filters, `FILTER_MERGE`
  carried a split's weaker forms up beside the conjuncts they weaken, and a split of the merged filter left them in a
  filter Calcite evaluates: `code = '5' AND (CAST(code AS INTEGER) = 5 OR kind = 'A')`, nothing declared, failed so
  where Calcite answers, new since the plan stopped deleting conjuncts. Also done, 2026-11-16: the split leaves
  above nothing that holds the service's form (`CosmosOperators.HoldsServiceForm`;
  `CosmosConnectionPlanningTests.NoWeakerFormIsCalcites`).
- **An `ANY` column ordered against a parameter raises over every value** — *small, precision.* Its parameter key joins
  the column's answers beside every class. Narrowing the classes by the parameter's own type (`Parameter.Of(n, t)`,
  carried into the vocabulary's parameter atom) would keep the reductions where the parameter is typed.
- **A typed comparison with a parameter raises over every scalar** — *small, precision.* `Typed.Parameter` is
  `Answers(state, T | F | U)`, which adds R over every scalar, so `RETURNING DOUBLE = ?` never reduces over a path that
  may hold a number, even a fraction, where `= 0.5` would; over a number declared within 2^53 of zero it is sent beside
  a contradicted `status`
  (`CosmosDeclaredFactPlanningTests.ATypedComparisonWithAParameterBesideAContradictionIsJudgedByItsPath`). A typed
  `ParameterOn` that answers as the reading's own cell answer does, from `CalciteParameterMeasurementTests`' rows, would
  keep those reductions.
- **A number pins no partition unless the declaration leaves the key one value** — *medium, routing.* Since 2026-11-10
  `Kept` keeps a numeric equality's window, which is no domain of one, so an equality with a number on a key routes to
  no single partition, makes no point read and deletes no partition in one request, through an `ANY`, `DOUBLE` or
  integer field or a boxed number against the `VARIANT` key column, unless the declaration leaves one value in the
  window: an integer, or an `enum` or a `const` with one member there, a fraction among them
  (`CosmosDeclaredFactPlanningTests.ANumberPinsTheKeyOnlyWhereTheDeclarationLeavesItOneValue`). The proper fix is a
  facts-graph rule that routes by the window's double, which every number in it shares, read by `Pinned`; it needs a
  measurement of how the service hashes a number into a partition key, whole numbers past 2^53 and a fraction whose
  double is whole among them, since a whole-partition delete applies no predicate. A promoted key's `VARIANT` column
  compares a number only in its own box (`Calcite.VariantEqualsOnlyItsOwnBox`), so a `Kept` that read that cell's boxes
  would keep the point and the pin there too. `docs/07`, `08` and `13` say a number pins only where the declaration
  leaves the key one value until then. Two routings beside it are precision, each older than "fail like Calcite" and
  the same on `main`, recorded here as measured in both hosts under both targets, not as a rule of where they apply
  (`CosmosDeclaredFactPlanningTests.ACastOfTheKeyToDoublePinsAListedFractionBesideANumberAndNoValueTheKeyIsFixedTo`).
  - *Through a cast of the text to `DOUBLE`* (*A cast to `DOUBLE` is read more loosely than a double rounds*, below).
    Measured: over a key the declaration lists as `[5.5, 7.25]`, `CAST(… AS DOUBLE) = 5` and `= 6` pin `5.5` and send
    `WHERE (c.ref = @p0)`, which finds nothing, where `RETURNING DOUBLE = 5` sends nothing; over one listed `[5, 7]`,
    `= 5.5` pins `5`; over one listed `[5, 6]`, `= 5.5` is sent with `WHERE (c.category = @p0)` and pins neither.
  - *Over a key the declaration fixes to one value.* Measured: over a required `const` of `5`, and a required one-member
    `enum` of `5`, `RETURNING INTEGER`, `BIGINT`, `DOUBLE` and `DECIMAL = 5`, `CAST(… AS INTEGER) = 5`, `CAST(… AS
    DOUBLE) = 5` and `= '5'` keep their `WHERE` and pin `5`, the cast to `DOUBLE` and `RETURNING DECIMAL` because the
    facts graph reads them coarsely and deletes neither; over an optional `const` of `5`, `RETURNING DECIMAL` and the
    cast keep and pin. Over a required `const` of `5.5`, or a one-member `enum` of it, the cast's `= 5.5` and `RETURNING
    DOUBLE = 5.5` are kept and pin. Over a required `const` of `"bikes"`, `= 'bikes'` is sent with no `WHERE` and no
    pin; over an optional one it is kept and pins. Over a required `const` of `true`, `c."$.ref" = CAST(TRUE AS
    VARIANT)` is dropped. Over a required `const` of `0.1`, `= '0.1'` stays in Calcite over a request with no `WHERE`
    and no pin, and so does `c."$.category" = CAST(5 AS VARIANT)` over a required `const` of `5`, which over an optional
    one sends `IS_DEFINED(c.category)` pinned to `5`. Beside the rest of a `WHERE` the pin stays: over a required
    `const` of `5`, `CAST(… AS DOUBLE) = 5 AND JSON_VALUE(c."DOC", '$.k') = 'x'` sends both pinned to `5`, and `k = 'x'`
    alone is pinned to `5`; over a required `const` of `"bikes"`, `= 'bikes' AND k = 'x'` is pinned to `bikes`, of `5.5`
    to `5.5`, and over a required one-member `enum` of `5` to `5`. A presence test drops a comparison of a key that is
    not required: over an optional `const` of `"bikes"`, `JSON_VALUE(c."DOC", '$.category') IS NOT NULL AND = 'bikes'`
    drops it in the host Chapter 21 describes, and it is still pinned. Read in the code:
    `CosmosPartitionKeyExtractor.TryExtractPrefix` reads the key's one value from the declaration under whatever
    condition is sent (`Pinned(OracleLicence.Kept)`), and `CosmosFilter.Implement` returns before routing where every
    conjunct is deleted, and a comparison kept in Calcite builds no `CosmosFilter`, so the pin is lost only where the
    request has no `WHERE`. A deletion is the facts graph's own verdict (`PredicateAtom.Over`), asked only of a conjunct
    it reads exactly (*A conjunct through an integer parse its declared bounds satisfy is still sent*). The fix is
    routing a statement with no `WHERE` by what the declaration says of the key, which the facts graph already holds.
- **A cast to `DOUBLE` is read more loosely than a double rounds** — *small, precision; older than "fail like Calcite",
  the same on `main`, and left for a change of its own.* `NumberCast.KeptOrder` meets the numbers a comparison
  through the cast keeps with a window (`Window`), which holds whichever way a conversion rounds, and keeps every string
  the path may hold beside them (`Converts`), whatever it converts to. Measured in both hosts under both targets, as
  what is sent, not as a rule of where it applies:
  - over an integer at most 100: `> 100`, `> 100.5` and `> 100000000000000000` are sent, each a request that finds
    nothing; `> 101`, `> 200.25` and `> 500` send nothing; under an `exclusiveMaximum` of 100, `> 100` and `> 101` send
    nothing and `> 99.5` is sent;
  - over an integer at least 0: `< -100000000000000000`, `< -4503599627370496` and `= -100000000000000000` are sent;
    `< -4503599627370495`, `< -101` and `< -1` send nothing;
  - over `"enum": [1, 2, 3]`: `= 30`, `= -30`, `> 5` and `< 0` send nothing; `= 3.5`, `< 4.5` and
    `= -100000000000000000` are sent; over `[1, 5]`, `= 3` sends nothing; over `[5.5, 30]`, `= 6` is sent and `> 500`
    sends nothing;
  - over `"enum": ["1", "2"]`, and over `{"type": "string", "enum": ["1", "2"]}`, `> 500` is sent whole as
    `WHERE (c.n > @p0)` and `= 30` as `WHERE (c.n = @p0)`, though `"1"` and `"2"` convert to 1 and 2;
  - over an integer from 0 to 50 with `"multipleOf": 10`, `= 25` and `= 15` are sent, `multipleOf` being read as
    nothing (Chapter 14's table).

  `main` sends each that is sent here, and answers the rest with no request. The fix reads the window under `DOUBLE` by the double's rounding where the literal's
  magnitude is below 2^52, as `RETURNING DOUBLE`'s `KeptEqual` does since "fail like Calcite"
  (`RoundingTo(DoubleBound.Of(literal))`), an ordering's by its bound's, and a listed or patterned string by the number
  it parses to; it moves plans. Chapters 7.3, 14.2 and 23 say only that such a comparison may send a request that
  finds nothing.
- **A cast to `DOUBLE` compared with a literal whose double no decimal holds is read as nothing** — *small,
  precision.* Over an integer at most 100, `CAST(JSON_VALUE(c."DOC", '$.n') AS DOUBLE) > 200.1` keeps nothing, yet
  sends `WHERE IS_DEFINED(c.n)` with the comparison kept in Calcite, one request that reads every document holding
  `n` to find nothing (with no `WHERE`, the whole container, where `n` is required), in both hosts
  under both targets, declared or not, where `> 200.25` sends nothing. The loader reads a number literal as the value
  Calcite evaluates, exactly, and `200.1`'s double has more digits than a decimal holds (`DESIGN.md`, *What it reads
  now*), so the conjunct is opaque to both graphs: the rendering graph writes only the path's presence, and the request
  is asked of that `WHERE`. In the host Chapter 21 describes, `main`'s reduce answered the same statement with an
  empty `Values` and no request; through the README's connection `main` sends the same request. The proper fix goes
  with the window's above: reading the cast, and such a literal, by the double's rounding. It moves plans, so it is a
  change of its own after "fail like Calcite".
- **A bare raw value reads the union's raise** — *small, precision.* Naming its column where the loader builds it
  (`Metadata/CosmosPredicateLoader.cs`) would read one column's rows.
- **The rendering graph lifts an agreement where a raise sits beside a truth value** — *left for a change of its own
  after "fail like Calcite".* So a filter
  Calcite fails on some documents, or on every one, may be sent and answered by the service: `JSON_VALUE(c."DOC",
  '$.body' RETURNING DOUBLE) = 2` over a required `"integer"` is sent as `WHERE (c.body = @p0)`, unbounded, bounded
  within a long or listed (`CosmosDeclaredFactPlanningTests.AReturningDoubleOverARequiredIntegerIsSent`), where Calcite
  fails on every whole number, which the service returns as its digits however it was written
  (`Service.IntegralNumbersReadBackAsHeld`); so is `RETURNING BIGINT = 5` over integers from 0 to 100. The loader writes
  `RETURNING` and a column of the type alike (`typed`), and a `DOUBLE` or `BIGINT` column reads those numbers, so the
  cells are no raise alone and the vacuity rule does not keep the statement in Calcite; telling the two apart in the
  loader, a row for each, would let the raise stand alone. A cast of the text to `DOUBLE` over an `enum` that lists a
  number beside a string or a boolean the cast cannot read is lifted the same way, the raise in that value's cell
  beside the truth values of the others: `CAST(JSON_VALUE(c."DOC", '$.n') AS DOUBLE) > 2` over `[1, 2, 3, "XL"]`,
  and `> 500` over `[5, "abc"]` or `[5, true]`, are sent whole as `WHERE (c.n > @p0)` and answered by the service,
  where Calcite fails on the string or the boolean, in both hosts under both targets, `main` the same. Whether that
  tolerance stands beside "fail like Calcite" is left for a change of its own.
- **A conjunct through an integer parse its declared bounds satisfy is still sent** — *small, precision.* Over a
  required integer from 0 to 100, or listed `[1, 2, 3]`, `CAST(JSON_VALUE(…) AS INTEGER) >= 0` and
  `RETURNING INTEGER >= 0` raise nowhere since 2026-11-12, yet both are sent as `WHERE (c.n >= @p0)`
  (`CosmosDeclaredFactPlanningTests.ARangeAnIntegerParseItsBoundsSatisfyIsStillSent`). A deletion is a verdict
  (`AlwaysTrue`), and the verdicts read the coarse reading (`PredicateAtom.Over`, from `On(state)`), which reads no
  spelling the service returns: `NumberCast` puts the parse's raise beside every number (`_parse`), and the typed
  reading's ordering answers every value of its type undecided beside a raise (`Typed.Order`). Only their cells
  (`RaisesOver` and `OnCell`, through `NumberCast.ParsesWhole` and `Typed.Raises`) read the served spelling, so the
  reduce sees that nothing raises and a deletion does not
  (`PredicateAtomTests.AnIntegerCastOverTheAccessorMayRaiseOnAnyNumber`: `Over` of a stored 30 is TRUE beside a raise,
  `RaisesOver` false). The proper fix is the coarse integer readings reading the served spelling as the cells do
  (`Renderings.ServedAsDigits`); it moves plans, so it is a change of its own, and the planning test above flips with
  it for the cast to `INTEGER`, and for `RETURNING INTEGER` once the facts graph reads it exactly, since only a conjunct
  it reads exactly is deleted.
- **A weakening true of every document is pushed where the regroup reads no complement** — *nit, RU.* Partitions 464's
  `CASE` weakens to `IS_NULL(c.category) OR IS_DEFINED(c.category) OR NOT IS_DEFINED(c.category)`, true of every document,
  and S pushes it: the regroup rules read a junction's unit, its own connective and a part twice, not a part beside its
  negation. A rule reading `p OR NOT p` over a part that is two-valued as the connective's absorbing element would make
  the weakening the constant, which the split rule pushes nothing of (`AWeakeningEveryDocumentSatisfiesIsNotPushed`).
- ~~**The text reading's preimage of a number reads its value, where Calcite renders its double**~~ — *done,
  2026-11-12; it gave wrong rows and empty answers.* The service holds an int64 as itself and any other number as its
  double, and returns a whole double as its digits (`Service.NumbersBeyondLongCompareAsDoubles`), and Calcite renders
  what it returns: a declared `0.10000000000000001` reads `'0.1'` and a `6.0000000000000001` reads `'6'`.
  `Renderings.MayRenderAs` and the `ANY` reading's `MayRender` decide by that double, the text reader's and the raw
  cast's cells cut at a number's double, and `Kept` keeps every number whose double the text's is, each case met with
  the types the path may hold before they are joined, so a declared string keeps its value
  (`CosmosDeclaredFactPlanningTests.TheTextOfANumberIsTheServicesSpelling`; population D reads each document as each
  target returns it). Both return a whole number within a long as its digits however it was written
  (`Service.IntegralNumbersReadBackAsHeld`), which the cells read since 2026-11-12, and the coarse readings the
  verdicts read do not yet (*A conjunct through an integer parse its declared bounds satisfy is still sent*, *The text
  reading reads a number by its double*); only how Azure spells a fraction whose double is whole was not measured, so
  that one is read both ways.
- **The text reading reads a number by its double, not by the spelling the service returns** — *small, precision.*
  `Renderings.MayRenderAs` admits every number text whose double is the number's, so `'30.0'` admits a stored 30, which
  both targets return as `'30'`: `= '30'` over a stored 30 answers TRUE or FALSE where it is TRUE
  (`PredicateAtomTests.ANumberWhoseValueTheTextSpellsMayRenderOtherwise`), and `<> '30'` keeps the number 30
  (`ADisequalityExcludesOnlyTheStringItsTextSpells`). Sound, and loose. Reading a whole number within a long as its
  digits (`Renderings.ServedAsDigits`) in `MayRenderAs`, `MayRenderWithin`, `Reading.RenderedAs` and the text reader's
  cells would narrow them; a fraction whose double is whole stays read both ways until Azure's spelling of one is
  measured.
- ~~**An integer cast of the text reads a cell of fractions as raising**~~ — *done, 2026-11-12; it was a cell answer
  false of its values.* A fraction whose double is whole within the type is returned as its digits, which the parse
  reads, so `CAST(JSON_VALUE(…) AS INTEGER) = 6` is TRUE of a stored `6.0000000000000001`, and under `BIGINT` an integer
  below -2^63 whose double is -2^63 reads too; the cell read as raising alone, which a verdict takes for no truth value.
  Such a cell now answers the raise beside each side of the literal its whole doubles may lie on (`NumberCast.Whole`,
  `PathCell.WholeDoubles`), and the integer casts' cells cut at the literal's double as well as its rendering
  (`ReaderEdgesTable`), so the fractions whose double is the literal are a cell of their own and a weakening's number
  branch is still proved (`CosmosDeclaredFactPlanningTests.ADeclaredTypeDeletesTheGuardThatAdmittedTheOtherTypes`).
  `PredicateAtomCellTests` found it once it read each value as each target returns it.
- **A cast of the text to `ANY` reads as a conversion no row measured** — *small, precision.* Calcite holds the text
  through it, so `CAST(JSON_VALUE(c."DOC", '$.q') AS ANY) = '6'` is TRUE of a stored `6`, where the raw value's
  `c.q = "6"` is not. The loader read it as the raw value and the translator wrote it as the path, an empty answer where
  Calcite answers the row; it is now the cast it is, unread, and the translator refuses it, so it stays in Calcite
  (`CosmosDeclaredFactPlanningTests.Numbers`). A row measuring its comparisons would let the rendering graph push it as
  the text's agreement.
- **A number's function key has no magnitude** — *small; h10 did not add it, h14's triage decides.* `FunctionKey` keys a
  number by kind alone, so every typed arithmetic operator answers `Differs` or `Fails` over a number, a sum that cannot
  wrap included, and no arithmetic place has an image: the census's 143 arithmetic pushes are listed Unproven
  (`reports/stage3-3A/h10/listing.tsv`). A magnitude class (within 2^31, within 2^53, within int64), its rows measured,
  and `RenderingImage` cutting a range at the turning points those rows carry (0, ±1, 2^31, 2^53) would license the
  ranges where they agree. `MOD`'s rows measure no zero divisor, at which Calcite raises (the crossing's caveat on
  `MOD`), so a class that licenses a remainder needs one measured; and a remainder is keyed at its divisor's type, so
  the rows `MOD:BIGINT` holds answer only for a `BIGINT` divisor. Selected, a remainder is still sent as the service's
  `%`, as every arithmetic operator in a column is until the columns are the graph's to decide.
- ~~**`POSITION` under the emulator counts a surrogate apart**~~ — *closed at h10.* The rows are the rule, so the
  emulator refuses `POSITION` over a subject that may hold a surrogate
  (`CosmosFunctionRowsGateTests.EveryBandTheEmulatorPartsOverIsRefusedThere`); no digest statement moved.
- **Two constants compared are a divergence S cannot see** — *small.* Azure compares two string constants by UTF-16
  unit and the emulator by code point (`Service.ConstantStringComparisonIsByCodeUnit`), but no form S reads compares two
  constants, so the declared divergences hold no key for it. A written form that does needs its key and both outcomes.
- **Orderings over strings that may hold U+0000 are unproven on the emulator** — *small, for the coverage line (c12).*
  The emulator orders a string holding U+0000 as U+FDD0 then `0` (`CosmosAnswer.StoredCodePoint`), so S proves `<`,
  `<=`, `>` and `>=` over strings only where the import says they hold no U+0000; `=` and `!=` with ASCII are exact
  whatever they hold, and since 3B so are `=`, `!=` and `IN` of two paths, the stored spelling being one to one
  (`Service.EmulatorComparesTheSpellingItIsSent`'s keeps). A path whose strings were never stated holds every class,
  U+0000 among them. If the check run finds such orderings common, what keeps U+0000 out of a path is a declaration to
  read, not a reason to read the comparator as code point. Since g10 that includes the raw orderings over `id`: the
  gate's 18 are S's under `Production` and declined under `Emulator`, where nothing keeps U+0000 out of an `id`. The
  translator's own order questions now match S there (`CosmosServiceOrder`, the fix for the emulator's U+0000): a sort,
  an extreme and an ordering over such text are declined under `Emulator` too.
- **`Sql.CosmosFunctionBodiesTests` did not run at D7** — *small.* It needs an Entra role assignment and a container
  made beforehand (its remarks), so the probe account ran the JSON type class's
  `TheTypeTestBodiesAnswerWhatTheServiceAnswersOverEveryKind` instead, which holds the same bodies over the catalogue's
  kinds and passed, and N13 names both targets on that. The older test reads the bodies over the document text a query
  returns; run it when a container for it exists, or retire it to the newer one.
- **The next probe-account run holds the projection at eleven more cells** — *small, whenever that run is approved.*
  D7 skipped it where Azure was declared `NotKept`: `Bare/None` at false, null and absent, `Not/None` and
  `NOT (c.v OR false)` at true, null and absent, and `Greater/String` below and equal. Those cells are filtered answers
  now, so `Holds` checks the projection there; the emulator's agrees at each, and Azure's has answered apart from its
  filter only over the parted range.
- **The reader's grammar is measured on the probe account** — *done.* Every proof the check run asserts under
  `Portable` rests on `Service.NotBindsTightestThenAndThenOr`. The probe account's run of 2026-10-22 passed its
  measurement, so the row names both targets. The same run held `CosmosEval`, the witnesses (53 documents) and the
  recall and gains statements to Azure, all passing, and its 649 `Holds` cells repeat the record of 2026-10-21 exactly,
  so no second record is committed. Still owed to a later run: the order witnesses 2^54 + 1 and 18014398509481986.0,
  which no catalogue holds yet, for splitting `Order/Number` per target.
- **The service-gated measurements each seed a container of their own** — *small.* The precedence measurement copies the
  fixture of the boolean-logic one (client options, emulator timeouts, a database a framework, one container, seeded
  documents, `Kept`), as most `Cosmos*MeasurementTests` do; one shared seeded-container fixture would take about 80
  lines off each.
- **A body atom of a rule the theory cannot read has no `D0` row** — *small.* `D0` makes no term, and the context never
  makes one for such an atom, though it is mentioned; its import defaults, counted constrained.
- **Running out of ids or epochs is reached by no test** — *small.* A bundle that meets `OverflowException` declines and
  retires its generation, and F's context loses its facts and fails no plan (g07, one list for both), but Eggnog 1.1.1
  cannot lower its limits (`EGraphOptions` has none), and an `OverflowException` a primitive throws arrives as a
  `RuleEvaluationException`, a fault. `RenderingGraphTests` tells the bundle as its catch would, and
  `JsonFactTheoryTests` a context's mention; the usage gauge is forced down, not reached.
- **A statement that admits one conjunct twice has no exact join** — *small.* The IR keeps both arms, and the claim's
  textually equal members are one row, so the rest of the junction is a junction of copies that no row gives members:
  partitions 150 and 187 at 200 predicates, never sent. Writing a rest's members where only copies are left is the fix.
- **A typed bound one off under an int is unproven, not refuted** — *small, for D12.* `RETURNING` raises over an integer
  written the other way, and `BIGINT`'s over an int-sized one, so an integer type's cells hold a raise beside their truth
  and none refutes: `_ts > 1700000001` written for `> 1700000000` is unproven, the column answering TRUE at 1700000001
  where the service answers false. The column's own reading (decision D12) would refute it.
- **P2 and P3 land only where U+0000 is ruled out** — *small, for the owner's O1.* Generate mode sends the orderings'
  forms, `c.label > @p0 OR IS_BOOL(c.label)` and `c.label < @p0 OR IS_NUMBER(c.label)`, exactly over a twin of `typed`
  whose declaration keeps U+0000 out of the label, and under `Production` over `typed` itself (`RenderingGainsTests`);
  over the undeclared label the emulator orders a U+0000 as stored, so under `Emulator` they are declined. A declaration
  is what a user writes for them there.
- **A typed inequality's type test guards structures, which the typed union cannot refute** — *small, for D12.* X2,
  the translator's control that dropped it (deleted at g20), let an object or an array through: `RETURNING` reads one
  as null, where the service's `!=` is true, and the column fails the statement, so the union read the cell `(UR,t)`,
  unproven. The spec expected Exact, counting strings and booleans alone. The column's own reading would separate the
  two, and `RETURNING`'s would refute such a drop.
- **Source B prints what the differential's operator table plans** — *small.* A raw value is a column only at a key
  path, so the container keys on three of the declaration's six paths and a raw reading of `b`, `o` or `o.v` is not
  printed, nor is a parameter, `IS_DEFINED` (`CosmosOperators` is not in that table) or a literal with a control
  character. At 30 trials 25 statements plan, holding 17 proofs over 1,360 declared documents; drawing for source B, so
  that more of its conjuncts push and prove, would weigh it more.
- **The witnesses run on the emulator leg alone** — *small.* `RenderingWitnessTests` and `CosmosEvalServiceTests` are
  service-gated, so on a leg with no emulator `refutations.tsv`'s emulator column reads `not run`; the witness run
  rewrites it where it runs, and writes `witnesses.tsv`, which CI archives from the Linux x64 leg alone.
- **A weakening shaped otherwise than its conjunct is unproven** — *small.* S pairs a form with an IR node only where the
  form is the join of its children's, so `IS_DEFINED(c.category) AND IS_DEFINED(c.price)`, pushed for `NOT (c."$.category"
  = 'bikes' OR CAST(… AS DOUBLE) > 50)`, and `IS_DEFINED(c.price)` for a negated `BETWEEN` are unproven, never refuted.
  Reading a negated junction through De Morgan, or a presence test over the cells of every path it names, would prove
  them; the weakening checks report them beside the others.
- **`typed:DECIMAL` is the clause and a `DECIMAL` column at once, so M10 is unproven** — *small, for D12.* The loader
  writes `typed:DECIMAL` for `RETURNING DECIMAL` and for a column typed `DECIMAL`, which reads a number's text exactly
  and raises over anything else (`Calcite.ColumnReadsWholeNumbersAsItsType`). The cells read the union, so the string
  `"2"` the clause parses is TRUE beside the column's raise, and M10's path there is unproven where §5.4 expected the
  definite cell: the translator's mutation line held nine of ten until it retired. S's plant of M10 is caught, source A
  judging a document in `RETURNING` mode. The coarse reading leaves the column's raise over a structure out of
  `IS NULL`. The column's own reading in the IR would give both back.
- **The guard is proposed for a parameter alone** — *small, precision.* The rendering graph's templates propose a
  comparison with a parameter beside the parameter's null test and with the path's own tests (`ParameterGuarded`,
  `ParameterRestricted`, `ParameterCompleted`), and the gate keeps the cheapest that holds. No template proposes such a
  form for two paths, so an equality of two paths that may both hold a JSON null stays in process. A guard template over
  a pair, each side's null test beside the comparison, would let the gate send it.
- **An `ANY` or `VARIANT` parameter pairs with nothing** — *small, a measurement.* `param:ANY` and `param:VARIANT` have
  no edges, so no reader kind, and a comparison with one forms no pair: an `ANY` equality with a parameter is declined
  at a cost in request units, the `VARIANT` comparisons as correctness fixes. Pairing an `ANY` needs its per-pair grid,
  how Calcite compares an `ANY` value with each class a parameter may hold, which no row measures.
- **A calendar date read through a cast and compared with a parameter is computed in process** — *medium, 3C's range.*
  Where its conjunct is the rendering graph's, `CAST(d AS DATE)` or `AS TIMESTAMP` of a declared ISO date compared with
  `?`, or with a `CAST`, `SAFE_CAST` or `TRY_CAST` of it to the cast's type, is declined, the graph having no reading of
  the cast. Under `=`, `<>`, `<=`, `>` and `IN` that is a correctness fix: the cast reads day `00` as the month before's
  last day, and the stored text the translator compared lost or kept that document at a month's end. Under `<` and `>=`
  the text agrees and the decline costs request units alone. 3C proves both as a range over the stored spelling.
- **A value the instant writer cannot write fails by name** — *small, 3C.* "Outside the range of the stored form"
  (`CosmosQueries`): a `DATE` or `TIMESTAMP` parameter before 0001-01-01 or past 9999-12-31, or a `TIMESTAMP` on
  9999-12-31 after midnight rounded up under `<` and `>=`, fails the statement where Calcite compares it; through
  Calcite's own driver a `TIMESTAMP` bound with `setLong` reaches 0000-12-31. It is reached through every comparison the
  writer still serves: a stored date's `SAFE_CAST` or `TRY_CAST`, a date cast in a conjunct the translator keeps, and a
  projected condition comparing a date cast with a parameter. 3C's writer writes every value.
- **A `UUID` cast compared with a parameter keeps its conjunct on the translator** — *small, a bridge to h26.*
  `RenderingFamily.Owns` refuses a conjunct holding a comparison of a `UUID` cast with a parameter, legality read off
  the IR's syntax: the stored writer spells one `UUID` one way, so the comparison is sound, but whatever else the
  conjunct holds is written as the translator writes it (*A conjunct the translator keeps still sends what the
  rendering graph declines elsewhere*). 3C's switch reads a `UUID` and takes the arm away.
- **`CosmosServiceOrder.Compare` and `Equate` stay until h42** — *small, deletion.* The translator's `CompareOrder` and
  `EquateOrder` still serve the conjuncts it keeps — an opaque term's literal orderings and two-path equalities,
  geography's distance, an ordering against a parameter there — so the comparison half of `Compare` and `Equate`, which
  3C was to delete, goes with them, at h42, or at 3E with the terms.
- **Two booleans ordered with false on the right rest on the two-path licence on Azure** — *small, the next
  probe-account run's.* The probe account's run of 2026-11-24 measured a path ordered against a boolean bound as a
  parameter, true and false both, so a boolean compared with a parameter is proved under every comparison; two
  `BOOLEAN` paths ordered rest on `Service.TwoPathsCompareAsAPathAndALiteral`, whose run never put false on the right.
  The emulators answer it (`CosmosEvalServiceTests`); a probe-account run of the row with false on the right settles it
  on Azure.
- **A cast of a parameter is no parameter of the cast's type** — *small, precision.* The loader reads a `CAST`,
  `SAFE_CAST` or `TRY_CAST` between two precisions of one temporal type over a parameter as the parameter
  (`Calcite.APrecisionCastKeepsATemporalParameter`), and any other cast of one as nothing:
  `c.s = CAST(? AS VARCHAR(3))` and `c.n < CAST(? AS INTEGER)` are opaque, and computed in process, the translator
  refusing them; a `UUID` cast of one it writes in the stored spelling. Reading such a cast as a parameter of the cast's
  type needs a row saying what each cast makes of every value Calcite's driver may bind, a text cut to its length or a
  number rounded, before the parameter's place may stand for it.
- **S weakens a `LIKE` a number or a boolean may match to its presence** — *small, Stage 3 (O7's loss 4).* Since the
  switch (h15) the loader's one reading reads `LIKE` of text against a literal pattern as an affix for both graphs, S
  sends it as the cheapest test that says the pattern where nothing else the path may hold matches it — a string proved
  (P7, the translator's until then), or a pattern no number's text or boolean's matches, `LIKE 'st%'` over an accessor
  as `STARTSWITH`, exact (`CosmosPlannerTests.LikeOverATextAccessorSendsStartsWith`) — and the printer writes
  `STARTSWITH`, `ENDSWITH` and `CONTAINS` from its forms. Where another kind may match, `label LIKE '3%'` over a stored
  30, S's weakening is the presence its accessor implies, where the translator pushed a string branch with `STARTSWITH`
  or `CONTAINS`, `NOT IS_STRING(p) OR STARTSWITH(p, …)`: O7's loss 4 (differential 6 and 44). RU, never rows. A guarded template for an affix,
  as C4n is for a comparison, would give it back, with the Rex builder's affix (below). The rows S reads are measured on
  both targets, the emulator since h06 and the probe account since run 1 (h14b): `IN` as membership (N4), the string
  predicates over values that are no string (N5), affixes (N6) and `LIKE` (N7) matched by code point, and how an
  integral number reads back (N11).
- **Azure's `CONTAINS` over a string that may hold U+0000 is anything** — *small, a matcher.* Azure's `CONTAINS`, and a
  `LIKE` of one run between two `%`, read a string only up to its first U+0000
  (`Service.NulEndsWhatReplaceAndContainsRead`), so `ServiceLeaf.Matched` answers either for such a pattern over a cell
  that may hold one, or for a pattern holding one, and the affix is proven under `Production` only over strings free of
  it (h14b). A matcher of its own, the pattern against the string's prefix to its first U+0000, measured as run 1 measured
  `codepoint`, would prove it there too. RU, never rows.
- **The emulator's `LIKE` over a stored escape is owed** — *done at h15b.* `(Like, String, None)` on the emulator was
  declared owed (`CosmosAxiomRows.Owed`), what its `LIKE` makes of U+0000 or U+FDD0 stored escaped unmeasured, so S
  proved no pattern of two runs or more there. rows2 measured it for `_` (`Service.LikeOneOverEachClass`), each escape
  two code points as the affixes' `storedcodepoint` matcher reads them, and h15b states the `LIKE` with that matcher
  (*The emulator's `LIKE` matcher is still owed*, below).
- **The Rex builder writes no affix** — *small, with the first weakening that holds one.* `RenderingRexBuilder` has no
  Rex for an affix form, so a weakening holding one is not pushed. None does: of the pull request's 915 weakenings under
  the asserted sets none holds an affix (line 13, DESIGN.md *Line 13 is the printer's round trip*), S weakening a `LIKE`
  over a path that may hold another kind to its presence (above), so at the switch the arm would have been written for
  no input and held by no round trip. It lands with the first weakening that holds one, or with the affix's guarded
  template: `LIKE` over the reading the atom was judged over, or a call of `CosmosOperators`, whichever the loader reads
  back, which the printer's round trip then holds.
- **No function row names `ABS`, `CEIL`, `FLOOR` or `SIGN`** — *small, a measurement; run 1 measured the rows as they
  stood.* `CEIL` and `FLOOR` are opaque to S, and a conjunct holding one is the translator's whole; `ABS` and `SIGN` are
  places S reads and declines, no row naming them. Each is a function row, Calcite's measured here and the service's on
  each target.
- **A raw column against a text is overridden by name under the emulator rule** — *small.* The owner overrode 3 real
  pushes under `Emulator` of a raw column against a text by name under the emulator rule (2026-11-03): a *stopgap*. The
  shape is a pair since 3B, a raw value read through a column being of the column's type (DESIGN.md, *A raw value read
  through a column is of the column's type*): the order differential's `<=($1, JSON_VALUE($0, '$.e'))`, `id` against
  `e`, is proved and sent under both sets over `orders_ascii`, whose declarations keep both strings below U+D800 and
  free of U+0000, as `CosmosDeclaredFactPlanningTests.ARawFieldComparedWithATextIsSentWhereTheDeclarationsProveIt` plans
  it. An `ANY` or a `VARIANT` column against a text is two kinds, and still no pair.
- **Q3's declines are accepted by name; a magnitude class would recover them** — *medium, after 3A.* The owner accepted
  (2026-11-03) the 43 `Production` and 50 `Emulator` pushes S declines for integer overflow, an `INTEGER` column with a
  small integer added, subtracted or multiplied, then compared or null-tested, a ternary's arm among them, and the one
  generated out-of-domain push (`LOG(c.price) > 50`), and (2026-11-04, after post1's triage) partitions 1792,
  `NOT ((c.category != 'Road Runner' OR (c.price * 3 > 5 OR …)) AND STARTSWITH(c.id, 'B'))`, under both sets; the
  branch's triage listed each by its text (line 6, `OwnerDecisions`) until h16 deleted both, and each stays in process,
  which the plan digests hold. Calcite computes in the column's type and wraps
  past 2,147,483,647, the service never does
  (`Service.IntegerArithmeticIsExactWithinLong`), and nothing bounds the column, so each comparison is computed in
  process: RU, never rows. A function key carrying a magnitude, read at the literal's critical points, would prove
  `c.price + n` wherever a declared range bounds the column; no column in the corpus declares one, and it needs function
  rows and an Azure measurement.
- **Run 2's declines are accepted by name, the case mapping's for the census alone** — *the owner's (2026-11-04);
  permanent for `_`; the case mapping's names went with the census at h16.* Run 2 measured each target's case mapping over the cased letters
  of every band and `LIKE`'s `_` over every class (`Service.CaseMappingOverCasedLetters`, `Service.LikeOneOverEachClass`):
  outside ASCII below the surrogates both targets leave letters Java maps, Azure's `UPPER` leaves the high band's
  ligatures, and the service's `_` matches a line terminator, which Calcite's never does. The owner accepted the declines
  by name before the run, and the branch's triage listed each by its text until h16 (reason `run 2: the service differs`,
  `OwnerDecisions`): at the gate over post2's capture, `_` 6 under `Production` and 3 under `Emulator`, the case mapping
  4 and 3. A `_` in a filter is RU, never rows: the filter runs in process, and an unpaired surrogate, which no target
  stores as one, would keep it there too. A `_` in a column is not declined at all and answers wrong values (*A
  projected `LIKE` holding `_` is sent over a string that may hold a line terminator*, above). Every case mapping
  named is beneath a conjunct that narrows its path to letters each target maps as Calcite does (differential 477,
  partitions 240 and 2763, `AFiltersValuesProveWhatAFunctionAsks` and a planted `UPPER(category) <> 'SPRINT'`): the
  census asked it at the statement's root, where the path may hold any letter, while S's admission states it beneath
  its round's node and proves it there. From the switch S pushes each, and the seven names went with the census at h16
  (DESIGN.md, *What line 6 asks after run 2*); a `_` in a filter stays in process, which the plan digests hold.
- **Two declines are overridden for 3A, their translator code kept** — *Stage 3, 3D and 3E.* The owner overrode by name
  (2026-11-03) a value `CASE` compared (1 real push under `Production`, 2 under `Emulator`), which S reads at h31's
  `Yield`, and an unnest element (3 and 2: `Unnest.FilteredElement`, `Unnest.TwoArrays` and a planner test), whose
  places are rooted at the container until 3D or 3E. The translator's code for both stays until then; the triage
  listed each by its text until h16, and the plan digests hold both since.
- **A raw equality with a number boxed `INTEGER` is the box's miss, read by neither graph** — *small, the miss
  rule's.* Since G8 S reads `CAST(30 AS VARIANT)` as the box it is, and a raw value as held in the box of the
  kind it holds (*Boxes, one-place tests and `LIKE`'s brackets are cells S's rules read (G8)*): a stored integer is boxed
  `BIGINT` and the literal `INTEGER`, so the equality is `FALSE` over a stored 30 (`Calcite.VariantEqualsOnlyItsOwnBox`).
  That is the box's miss below, a cell no rule reads, so S reads no atom of it and it stays Unproven rather than read
  wrong. Since the switch (h15) F reads the same terms by the same box rules, where it read the boxed literal as the
  literal and its atom was TRUE or FALSE over a cell holding 30 where Calcite answers `FALSE`. Differential 237 and
  partitions 611 and 779, the `raw IN (n, 'n')` the text-equality alternatives write, stay in O2's residue on their
  merits: under either graph each point is a comparison with its own box, the number's the miss, so they wait on the
  miss rule, not on the box.
- **S declines at the filter beneath some guarded pairs the gate holds implied** — *small; RU, never rows; triage at
  h14.* Implication needs no exact arm, so the gate holds C2 implied past 2^53 and over `RETURNING DECIMAL` at `=`, `<=`
  and `>=`, where the Rex's `case` is Unproven to S: 12 of the grammar's 104 cased shapes, 20 of the corpus's 144 cased
  weakenings (h09). Since the switch (h15) the filter beneath asks S of them and admits none: 20 of the 178 weakenings
  holding a `CASE` in the pull request's run are declined there (line 13), and the split rule pushes only what that
  filter admits of each, asking S's weakening of the pair in its stead, RU, never rows; the round-trip tests accept a
  decline only there. The proper fix, should h14 list one: the lift asks S of the pair's arm beneath `IS_NUMBER(p)` before it
  writes the pair (a rule). The `DECIMAL` asymmetry, `<`, `>` and `<>` proven where `=` is not, is read then too.
- **`NulOrdering` is not built** — *an `Emulator`-only recovery; declined at h09.* The owner's rule for the emulator
  (the smallest sound rule wins: refuse) stands against it, and it needs a `CONTAINS` form with its evaluation, printer
  and rows; a raw `CONTAINS(p, '\0')` matches nearly every string on the emulator (emu-nul §9), so it is measured again
  first. #246's refusals stand; nothing under `Production` would move.
- **An element written apart or in a column is read as unmeasured** — *small, Stage 4 or with `ITEM`'s family.* An
  element is read through the text accessor, `RETURNING`, `JSON_QUERY` and the raw accessor, each as of a path
  holding it where `Calcite.ReadingsOfAnIndexAreAsOfAPath` names it, as it names each today. `ITEM` over a raw value,
  a field of an element, and its raw value in a column, still read the element reading
  (`PredicateAtom.ElementReader`), a reading of its own with no rows: an `ANY`'s `ITEM` raises over a scalar and a
  `VARIANT`'s element is unboxed (`Calcite.ItemIsNullWhereNoElementIs`), and no run measured the rest, so both graphs
  read them as unmeasured, F proving nothing of their characters. Rows of their own would let F and S learn from them.
  The audits of a reading name it with its reason and ask nothing of it (`LoaderReadings.Unchecked`): every atom over it
  keeps every value and may raise over every class, and no run measured an element reading beyond a `VARCHAR ARRAY`'s
  text, so `IrEval` could read it only as `Kept` reads it. `CosmosDocumentPaths.From` reads a subscript for the loader
  alone, so a declaration's facts about elements, a partition key and an order still refuse one.
- **`LIKE` with `_` or a backslash, and over a cast to `CHAR`, is never decided by F** — *small.* F decides a match only
  of the text accessor over a known string, against literals and `%`; `_` is one code point to Calcite's regex and a
  backslash may be its escape, and `CHAR` pads. Each is TRUE or FALSE where the text is not null, which is sound and
  learns nothing of the match.
- **A compound condition of a `CASE` is never two-valued** — *small; h14's triage found no loss.* `twovalued` is derived
  of atoms alone (h08), so a junction or negation as a condition reads its else-arm wide, which is sound and may cost a
  cheaper narrow form. No push of the census is Unproven for it alone (DESIGN.md, *What the triage closed*), so the two
  rules over junction sides and negation were not built. Should a push come to need them, they are two rules more, their
  cost weighed with the rest at the end-of-plan evaluation.
- **The ternary rule reads no failure of an arm off its stratum** — *small; held at h10 by the image rule, owed when a
  failing key is licensed.* An arm's agreement is proved on its own stratum's cells; arithmetic fails the statement
  (`Service.OutOfDomainArithmeticFailsTheStatement`). A computed place reaches an arm from h10, but it has an import only
  where every key its cells fall under answers `Same` on every target, which a failing key does not, so no form over a
  failing place agrees. Arm failures under the ternary are read from the arms' own agreements alone: nothing in S
  evaluates the ternary over its parts (its C# evaluator, unused by the graph, is gone). When a magnitude class licenses
  arithmetic, the rule reads that the arms fail nowhere, or a measured row says the service skips the arm it does not
  take (DESIGN.md, *A `CASE` in S*); an `evaluate` rule for the ternary is the other way, at one rule.
- **An `UNKNOWN` arm is no constant S writes** — *small; h14's triage.* The truth-constant rule reads only `TRUE` and
  `FALSE`, the two `Service.AConstantIsItsOwnTruth` measured. A missing else is read by the absorbing rule, but
  `CASE WHEN c THEN NULL ELSE b END` gives its ternary no best. Citing Kleene's rows (`KleeneTables.AbsorbingElse`) for
  `UNKNOWN` as the constant that keeps no row at a position would give it back, as data.
- **S's rules are held by family, not by a count** — *note; the owner's.* There is no rule cap: the rules are held by
  family, each by name (`RenderingTheoryTests.TheTheorysRulesAreHeldByFamily`), so a rule that moves, goes or is swapped
  is seen, and what they cost is judged at the end-of-plan evaluation. As built S holds 78: the ternary one template
  written twice and a truth value's constant a rule of its own (h08), five of h10's six, a call's reading of its place
  being the bundle's, h11's two, h12's one, rawtyped's one, a raw value read through its declared column, and F2's one.
  The rules still asked for — the two compound two-valuedness rules (above), h09's lift asking S of the pair's arm
  (above), an `evaluate` rule for the ternary if an untaken arm's failure must fail it — are built when a push needs
  them.
- **The string functions' column bridge** — *bridge, deleted at h37.* Since G6 `CosmosRexTranslator.RequireStringFunctionsAgree`
  asks the schema's S of each call the function rows name (`RenderingOracle.ImageOf`, DESIGN.md, *The column bridge asks
  S's image*): the call as the loader that reads places reads it, its paths and calls imported as the translation's facts
  hold them, and the place's import read; no image, or no S asked (S turned off, a translator with no schema), keeps it
  in process. The legality the rows do not carry stays the bridge's (`CosmosFunctionSpellings.Refusals`). J1's `WHERE`
  half is S's since the switch (h15): a call in a filter is a computed place S proves and the printer spells, and the
  bridge is asked only of a column and of a conjunct the translator still writes, one holding an opaque term or a `UUID`
  cast compared with a parameter. What S does not yet image that a user may miss:
  - A `REPEAT` whose subject only a `maxLength` bounds: S keys its result by the longest string the subject's cells
    name (`RenderingImage.ResultKeys`, G6's fix), an `enum`'s or a literal's, and reads no length bound, so the service's
    10,000 code points are proved over a domain alone. S's import of a string's length bounds (`JsonFactSet.LengthsOf`)
    gives it the rest; no corpus plan holds one.
  - A call nested deeper than S images (`RenderingTheory.PlaceDepth`, four passes of the place, image and assume
    strata): it gets no image, and only its own conjunct is unproven, the run completing within its budget; none in the
    corpus.
  It goes when S writes the column (h37).
- **A string ordering over a raw `ANY` accessor may raise in process** — *done at h15.* The Rex builder writes a
  weakening's string ordering over the path's raw value, which for an accessor is the raw accessor, and Calcite
  compares an `ANY` with a string by the value's runtime class, raising over a stored number or boolean, where the
  conjunct, reading the text, does not. The switch's first build kept a member the filter beneath declines in process,
  where such a member would fail the statement, and the partition gate over EN20260907 found seven predicates failing
  so, by an ordering's cast or a type test with no body. Since then the split rule pushes of a weakening only what the
  filter beneath admits through S and drops the rest (`CosmosFilterSplitRule.Admitted`), so no member is left in
  process to raise, and an ordering that filter admits is the service's.
- **A `CHAR` field may be read exactly on its row** — *small, a gain.* `Calcite.ACharColumnComparesTheStringItHolds`
  says how Calcite reads a `CHAR` column beside everything the loader reads it beside, and `Kept`, the rendering graph's
  cells and `IrEval` read a `CHAR` field by it, but the exactness row names `raw:VARIANT`, `raw:ANY` and `raw:VARCHAR`
  alone, so a `CHAR` field is coarse: no deletion, lowering, later round's stratum or arm rests on it
  (`CosmosOracleTests.ACharFieldIsReadCoarselyUntilNamedExact`). Naming `raw:CHAR` in the row would let them, once
  `PredicateAtomCellTests.EveryExactReadingAnswersAsItsCell` holds its cells to `IrEval` beside a literal and a
  parameter. A parameter is the column's `CHAR`, the string bound cut or padded to its length (`CosmosQueries.Converted`
  pads one the same way), and the IR keeps no length, so `IrEval` tosses a coin over a string beside one and `= ?` stays
  Unproven there until the IR keeps the column's length.
- **Two casts to text a row names are built by no loader shape** — *small, a gain.*
  `Calcite.EqualValuesReadAlikeCompareEqual` names a raw value's cast to text through a `VARCHAR` and through a `CHAR`
  column, and the loader reads a cast to text of a document value alone, a column typed `ANY` or `VARIANT` or the plain
  accessor (`CosmosRexShapes.IsRenderedDocumentValue`), and a cast of a `VARCHAR` or `CHAR` column as no value, so its
  conjunct is opaque and no corpus statement builds either reader. The audits ask both, so that every reading a row
  names is checked (`LoaderReadings.Unbuilt`). Either the loader reads the cast, a gain, or the rows' readers narrow.
  Nor is `LIKE` over the raw value through a `VARIANT` column a shape the loader meets, the validator casting a
  `VARIANT` subject to text, so the audits ask it no `LIKE` (`Liked`).
- **A cell answers `LIKE` as anything through a reading that reads no string as itself** — *small, a gain.* Where a
  reading's rows read no string as itself, as `JSON_QUERY`'s, a typed number's and `RETURNING BOOLEAN`'s do, the facts
  graph reads its `LIKE` as a raise and as UNKNOWN, where the coarse reading answers by the null test; a cell answers it
  as anything, so those cells stand outside the coarse answer
  (`PredicateAtomCellTests.CellAnswersStayInsideTheCoarseAnswer`, `Unread`). Reading it on a cell as the facts graph
  does would let the rendering graph decide it.
- **The audits' stand-in for Calcite parts from it in three places** — *small, soundness of the tests.* `IrEval` stands
  in for Calcite in the audits of a reading, and:
  - Calcite's reader fails a `VARCHAR` or `CHAR` column over a string holding a lone surrogate, which it does not
    decode, where `IrEval` reads the string; and the in-process comparisons never hand Calcite one, since
    `Documents.Json`, which writes their documents and the emulator comparisons' too, writes a lone surrogate as U+FFFD.
    So where `IrEval` reads one, Calcite reads U+FFFD, and `JsonQueryAnswersTheTextTheEvaluatorReads` leaves them out.
    The service stores none, so no plan meets it.
  - Calcite's reader fails the row whatever the predicate reads: over a `VARCHAR` column `v` holding 5 beside one
    holding "y", `"w" = 'y'` alone fails the statement, as do `"v" = 'x' OR "w" = 'y'` and
    `CAST("v" AS INTEGER) = 1 OR "w" = 'y'`, where `IrEval` reads a column's failure per reading and answers TRUE. A
    failed statement gives no truth to keep, so no `Kept` and no exactness rests on it.
  - `Statements.Besides` draws three columns, `VARIANT`, `ANY` and `VARCHAR`, so a `CHAR` column reaches population D
    through the twins alone.
- **A computed place over a cast could be spelled under a guard** — *small, a gain.* A call over a cast gets no spelling
  (`SqlValue.PathSpelled`), since its path spelled as the operand would name the value the service holds where Calcite
  computes over the conversion. A cast of the text to a number could be spelled under a guard that the path holds a
  number, as the translator's guarded comparisons are; until then such a place is opaque, and the rendering graph keeps
  its presence weakening.
- **The cast to `BIGINT` is read exactly beside literals its coarse answer is too narrow for** — *small, soundness;
  older than the evaluators' modes.* `Calcite.TheFactsGraphReadsTheseReadingsExactly` names a cast of the accessor to an
  integer type beside a number, which holds only where the coarse answer on a cell's state holds every truth the cell
  gives. Under `BIGINT` it does not beside a literal from 2^52 on, or past the type's limits: `CAST(JSON_VALUE(…) AS
  BIGINT) = 9007199254740992` answers TRUE or FALSE on a stored 9007199254740993, which the emulator returns as 2^53
  where it was written with a point, and FALSE or a raise on its cell's state; and so do `<` and `>=` there and beside
  -2^63, and `=`, `<` and `>=` beside 2^63, -2^63 − 1 and 4503599627370496.5, over cells of integers whose doubles are
  the literal's. The cell reads a stored integer from 2^52 on as the emulator may return one written with a point, as
  its double (`Renderings.PointedSide`), and the coarse answer reads it as written and as the service returns a number
  not written as an int64 alone. `PredicateAtomCellTests.EveryExactReadingAnswersAsItsCell` finds all twenty with those
  literals added to its grid, alike before the modes and after; its own literals reach none. Whether a plan reaches one
  is unchecked. The proper fix has the coarse reading read the pointed side as the cell does, beside the audit of what
  every reading keeps (DESIGN.md, *The audits of a reading take their readers from the loader*).
- **A filter kept in process over a view projecting a reading that can refuse** — *small, soundness; on `main`, and
  planned without the trimmer since a member of a weakening that a filter beneath or the declaration applies is not
  pushed.* Where nothing of a filter over a view reaches the service, the view's projection is still converted, and the
  statement selects it beneath the filter Calcite evaluates: `SELECT t."n" FROM (SELECT c."DOC", JSON_VALUE(c."DOC",
  '$.n' RETURNING INTEGER) AS "n" FROM products AS c) AS t WHERE INITCAP(JSON_VALUE(t."DOC", '$.name' DEFAULT 'q' ON
  EMPTY)) = 'Steel'` sends `SELECT VALUE { "DOC": c, "n": (IS_NUMBER(c.n) ? c.n : null) } FROM products c` and fails
  over `{"n":1.5,"name":true}`, which Calcite drops on the case fold before it computes the column. The split rule
  pushes no weakening over such a projection, nor over a view above it, where the transpose carries the filter beneath
  it (`CosmosFilterSplitRule.ReadsWhatCanRefuse`), only the conjuncts it admits, the pair `main` registers; where the
  transpose declines, the filter stays above the view either way and the pair is registered whole, so sixty `LIKE`s of a
  case fold of one text column of the view beside `t."a" = 'k'` on another select the column under `WHERE (c.a = @p0)`
  and fail, through a connection, over `{"a":"k","b":"q","n":1.5}`, which Calcite drops on the `LIKE`s. The residual
  projection neither moves such a column beneath its filter nor carries a path the filter reads by such a reading; but
  the view's own shape puts the projection there and the converter's width prefers it to the item whole. Which plan the
  cost model takes over those pairs is not the split's. Planned without the trimmer, a member of a weakening that a filter
  beneath or the declaration applies is not pushed (`CosmosFilterSplitRule.Admitted`), and the half left can be the
  one the transpose writes beneath the view's projection for the pair over it, so the two are one node and the cost
  model takes the narrower projection: over a view filtered on `JSON_VALUE(c."DOC", '$.name') > 'R'` projecting the
  name as `nm` and `n` `RETURNING INTEGER`, `CASE WHEN INITCAP(t."nm") = 'Steel' THEN t."n" > 2 ELSE FALSE END`
  selects `n` under Production, beneath `WHERE (((c.name > @p0) OR IS_BOOL(c.name)) AND (c.n > @p1))`, and fails over
  `{"name":"S_teel","n":3000000000}` and `{"name":"Zinc","n":2.5}`, which Calcite drops on the case fold, and so,
  under both targets, does `INITCAP(t."id")` over the view unfiltered, whose definedness test the declaration makes
  true; pushed again, as on `main`, that test kept the half apart and the document was selected. Through a connection
  they plan as on `main`. The proper fix is legality where the statement's projection meets a filter Calcite evaluates
  above the converter: whether the column's reading can refuse, asked by `CosmosJson.CanRefuse` of its type today and by
  the theory once *Whether a reading can refuse is asked by its type alone* is done. No rule of the adapter asks it
  there today.
- **A traversal over a view projecting a reading that can refuse** — *small, soundness; on `main`.* `SELECT v."n" FROM
  (SELECT t."DOC" AS "d", t."n", x AS "tag" FROM (SELECT c."DOC", JSON_VALUE(c."DOC", '$.n' RETURNING INTEGER) AS "n"
  FROM products AS c) AS t, UNNEST(StringToArray(JSON_QUERY(t."DOC", '$.tags'))) AS x) AS v WHERE
  INITCAP(JSON_VALUE(v."d", '$.name')) = 'Steel'`, bare and as a host plans, plans `SELECT VALUE { "DOC": c, "n":
  (IS_NUMBER(c.n) ? c.n : null) } FROM products c WHERE IS_DEFINED(c.name)` beneath a calc holding `StringToArray`,
  which has no in-process body, and fails to implement ("cannot translate call StringToArray"). Through a connection
  `UNNEST("StringToArray"(JSON_QUERY(c."DOC", '$.tags')))` over the container itself fails so too, no request sent. With
  `JSON_VALUE(c."DOC", '$.type') = 'Park'` in the view, bare, the traversal reaches the service, `… "n": (IS_NUMBER(c.n)
  ? c.n : null), "EXPR$0": t0 } FROM products c JOIN t0 IN c.tags WHERE ((c.type = @p0) AND IS_DEFINED(c.name))`, and
  the refusing column is selected beneath the case fold kept in process: the split rule's question of what can refuse
  (`CosmosFilterSplitRule.ReadsWhatCanRefuse`) walks projections and filters, not a traversal's left side. The proper
  fixes are legality at the conversion, so that no node Calcite implements holds a function with no in-process body, and
  that question asked of a traversal's left side as of a projection beneath.
- **calcite-core's snapshot moves beneath the digests** — *note.* The Apache.Calcite packages resolve `calcite-core`
  1.43.0-SNAPSHOT, so the build a run converts is whichever its caches last resolved (§8, *The build follows Calcite's
  newest snapshot*). 3A's digests were taken over build 336 with Apache.Calcite 2.0.1-pre.267; over build 346 with
  pre.282, which `main` has moved to, they are byte-equal to those at `13fd800` for both targets. A step that records
  digests names the snapshot it took them over.
- **The string functions over a raw reading or a bound read off a path** — *rows owed, the owner's to schedule.* No row
  measured a string function through the raw value (the split rule's spelling of a fold under a rendering), a
  `VARIANT` column cast to text (the partition key's `UPPER(c."$.category")`), or a count read through `typed:INTEGER`
  or a cast of the text to a number (a `SUBSTRING`, `LEFT` or `RIGHT` start or count from a column or a `POSITION`),
  so S has no image of such a call and the bridge, reading S's rows, keeps it in process: the corpus held one, 487, and
  docs/ says so (Chapter 7.3, Appendix B.2). `CosmosPlannerTests.ACaseFoldedSuffixOverARawPathIsFoldedInProcess` holds
  the second, restated at g234 from `ACaseFoldedSuffixOverARawPathNeedsNoGuard`, which expected the `ENDSWITH` and had
  failed since owed. A witness read through each, beside the text, gives it rows.
- **3A crosses its size checkpoint** — *note, Q13; the owner's at the pull request's opening.* Production (`Adapter`
  `.cs`) against `origin/main` is +3,429 / −773, net +2,656 at the review answers, of which the census's branch-only
  hooks are +76 / −3: +2,583 net to stay. The review's cuts (the ternary's evaluator, the critical points, the result
  keys, one value-class mapping, `FunctionSubjects` and `Readable`) are in it. With h14b–h16 still to come (+70 to +140,
  −160 to −360), 3A ends near +2.3k to +2.6k against §11's "take the cuts above +2.0k", so §11's named cuts (−0.37k to
  −0.54k) are owed in 3B, or at h16 where they fit. Tests (`.cs`) are +5,684 / −201, net +5,483, of which the census's
  branch-only +1.29k goes at h16: about +4.2k to stay beside the run records, over 3A's +3.5k ceiling before h14b.
  At the switch (h15) the same measure against `origin/main` (`aea0f71`) is +11,749 / −1,774, net +9,975, and tests
  +13,624 / −1,313, net +12,311: the switch itself +1,159 / −663 (net +496, where the spec sized it at +50 to +100) and
  tests +1,546 / −882 against `9bf56e6`, the steps between the review answers and the switch the rest. So the estimate
  above no longer stands, and the checkpoint and §11's cuts are the owner's to read again before 3A opens. At h15b
  production is +12,071 / −1,918, net +10,153, and tests +13,745 / −1,337, net +12,408: h15b itself +412 / −234 (net
  +178) and tests +370 / −273 (net +97) against the switch (`0902996`). At h16 production is +11,988 / −1,927, net
  +10,061, and tests +12,263 / −1,342, net +10,921: h16 itself +6 / −93 (net −87, where §11 sized −160 to −360, the
  translator's predicate writers staying with the conjuncts that still reach them) and tests +99 / −1,943 (net −1,844,
  the census's branch-only tests among them) against run 4 (`a2b742c`). h16 took none of §11's named cuts: the
  constant accessor, the parameter writer, the recheck's walk and V2 rest on parameters and columns (3B, 3C), and the
  moved readers serve the translator until h37, so 3A opens at that net and the checkpoint is the owner's there. The
  spec states the checkpoint against `821295f`, `origin/main` after #245, where its code was read, cumulative: h16 there
  is production +13,805 / −3,361, net +10,444, and tests +14,477 / −1,397, net +13,080. After review 3's follow-up
  production is +11,969 / −1,951, net +10,018, against `origin/main` (`aea0f71`) and +13,786 / −3,385, net +10,401,
  against `821295f`, and tests +12,395 / −1,344, net +11,051, and +14,609 / −1,399, net +13,210: the follow-up itself
  +101 / −144 (net −43) and tests +198 / −68 (net +130) against h16 (`504d52b`). It cut nothing for the checkpoint,
  which the owner reads when the pull request opens (Q13).
- **Every branch-only line goes at h16, checked by a grep** — *done at h16.* `CosmosRenderingCapture.Census` and its
  tee, the `Planned` hook in `CosmosImplementor`, the `Translated` hook in `CosmosRexTranslator` and the `Rewritten` one
  in `CosmosFactRewriter`, `TranslatorCensus`, `WhereTriage`, `OwnerDecisions` and the test reader's syntax half went
  together, and `git grep -n -i "branch-only" -- src` finds nothing (DESIGN.md, *The deletions (h16)*).
- **A weakening's test over a declared field is not pushed** — *done at h15b.* The owner decided on 2026-11-08 that a
  filter Calcite fails on every row fails as Calcite fails it (DESIGN.md, *Vacuity is a table*); since the raises step S
  reads it so, a test carrying its reading's raise, and since the switch (h15) the production path reads one reading S
  owns, so a statement holding a test of a declared field or of a call, or an ordering over a declared `VARIANT`, stays
  in process and fails as Calcite fails it, where the translator pushed it whole, and the manual's account (Chapter 7.3
  and 7.5, 8.2's table, 22, 23 and Appendix B.5) holds. A weakening's Rex is the other half: `RenderingRexBuilder` wrote
  a type test over a path's raw value, which for a declared field is the field itself, `IS_DEFINED($4)` over
  `c."$.category"`, which Calcite's body raises over, and the switch's first build kept what the filter it is pushed in
  does not admit in process, where it would fail. So the grammar writes no test over a reading its body raises over
  (`RenderingRexGrammar.Raising`), and such a weakening is not built: 17 of the pull request's 915 (line 13), RU, never
  rows. S implies no form the builder does not write (`rex-writable`), so where every weakening of a conjunct needs a
  presence or null test of the field, none is pushed: 20 of the gate's moved statements under `Production` and 29 under
  `Emulator`, three more beside the owner's reason (DESIGN.md, *What the switch moved is listed*). Since h15b the
  builder writes such a test over the path's raw accessor over the input's document column, `JSON_VALUE(DOC, path)`
  (`RenderingRexBuilder.Accessor.Retyped`), which the body takes apart and whose row is the raw value's own, and pushes
  no weakening holding a test of a path where the input holds no document column; the grammar's `Raising` named a call's
  place alone. Review 3 deleted `Raising`, `Unordered` and that veto, three C# answers to what Calcite makes of a Rex:
  the builder writes a test over the field or the call where no accessor reads the path, and the filter beneath declines
  it, its body's raise a row (`testreads`), so the split rule drops it (DESIGN.md, *The switch (h15)*). Against h15's
  digests every line h15 listed as declined for this entry (20 under `Production`, 29 under `Emulator`) or for the
  owner's reason (20 and 21; 3 and 3 for both) sends the field's test again, each a weakening
  (`reports/stage3-3A/h15b/listing.tsv`): 106 and 122 moved lines give one back, 57 and 64 a `WHERE` where none was
  sent, 14 and 21 a tighter one, 32 and 34 the same documents and 3 and 3 in place of an element's weakening (each sends
  both since an element's raw value is read as a path's: DESIGN.md, *An element's raw value is a path's*), and 20 and 16
  more hold it in the plan's weakening beside a statement sent as before. Line 13's 17 that test `label` above a
  projection, whose input holds no document column (differential 41, 42, 44, 45 and 62), are still not pushed there;
  each statement sends its test beneath the projection, as at h15.
- **A raw reading names its column only where a field declares one** — *small.* The loader names the column a declared
  field's type names under S's reading alone, `VARIANT`, `ANY`, `VARCHAR` or `CHAR`; an accessor, an item chain and the
  cast-to-`ANY` marker read the columns' union as before (h12), and F reads every raw value through the union. A
  raw value under a function over any of them, or an affix's negation over its cast to text, stays Unproven, as the
  union parts them; none reaches the gate's census. A `CHAR` column's own row
  (`Calcite.ACharColumnComparesTheStringItHolds`) measured it beside a literal and a parameter alone and gives it no
  order, so a `CHAR` field compared with another reading is a pair placed by none, TRUE or FALSE where both sides hold a
  string and never proved there, where a `VARCHAR` field's is (3B). Seen in scratch: two `CHAR` columns of one length
  compare as written (`=($1, $3)`); of two lengths Calcite casts the shorter (`=(CAST($1):CHAR(4), $2)`), so equal
  strings compare unequal, and the loader reads the comparison as opaque; beside a `VARCHAR` column `=` casts to
  `VARCHAR` and an ordering does not (`<($1, $4)`). The IR keeps no length, so a raw `CHAR` pair cannot be placed by its
  strings until it does; a row measuring the pairs of one length would then give them their order.
- **No affix S prints has run on the probe account** — *small, the next probe-account run's.* Run 1 ran C6 on the
  switch's subset under `Production` (`Runs/2026-11-04-probe-account-conformance.tsv`, 259 forms, 0 divergences), when
  the switch's run at the gate proved no conjunct's best with an affix there, so what licenses one on Azure is N5–N7's
  lines alone. Since the switch (h15) S proves a `LIKE` over a declared string as its affix, the subset holds them, and
  C6 runs them on the emulator; the switch called no probe account, so the next run of the subset on it (about 260
  forms) runs them as printed.
- **Some Azure cells have no recorded run line** — *small, the next probe run's.* `EveryAzureClaimHasARecordedRun`
  holds an outcome's cells to a committed run record, and the witness probe's rows to its record, but a row's other
  shapes claim Azure with no line of either: `Service.AffixesMatchByCodePoint`'s `Folds` (a true flag folding as `UPPER`
  and `LOWER` do, six cells), `Service.NulEndsWhatReplaceAndContainsRead`'s `Truncations` (two),
  `Service.LoneSurrogateIsStoredAsReplacement`'s `StoredAs` (two), `Service.LoneSurrogateParameterIsNeverSent`'s `Unsent`, and
  `REPEAT`'s `Zero` and `PastRepetitionBound` cells, each resting on its measurement's pass on the probe account and the
  test's name (review 3). The next run records each as a line its row reads, and the test reads those shapes too.
- **Azure's literal operands stop where run 3 left them** — *small, the next probe run's.* Since fix6 the rows key
  `REPLACE`'s search and replacement and `SUBSTRING`'s length (DESIGN.md, *The defects answered before h15*), measured
  on the emulator over every kind and band, and since run 3 on Azure the replacement over every kind and band and the
  length at 0 and below 0 too (DESIGN.md, *What the probe account answered (run 3)*), and since run 4 the search, read
  from a path, over every kind and band as well (*What the probe account answered (run 4)*). Since g1's fix round a
  concatenation's and a repetition's literal is keyed apart from a stored operand (`FunctionKey.Literal`), and
  `POSITION`'s pattern as the operand it is, each with rows only as the runs sent it: on both targets a string of no
  band and not empty (`z`, `0`, `1`) and a count of 2; on Azure a count of 0
  (`Service.ReplicateStopsAtTenThousandCodePoints`) and, from run 3, a concatenation's literal holding U+0000 or U+FDD0
  and a repetition's holding U+0000, which pushes nothing alone, a literal being keyed by no band as well and no run
  having sent a repetition one of no band; and on the emulator the literals it stores escaped. So on both targets a
  concatenation whose literal is empty or holds any other band, a `REPEAT` of a literal subject and a `POSITION` whose
  pattern is a path or a literal that is empty or holds any band are computed in process, and on the emulator a `REPEAT`
  of a count of 0, until a run sends each: on the probe account `CosmosStringFunctionMeasurementTests.Functions`'
  spellings with literals of each band and empty, on the emulator a count of 0. A path pattern keys as a literal does
  where the declaration proves it present and every string it may be one of them.
- **`Membership` reads an `OR` of equalities over literals alone** — *small, G8's remainder.* Since fix6's fix round a
  loading that reads places reads a number Calcite wrote cast as the casts' terms, and S's rules and rows derive what it
  denotes and which readings take it (DESIGN.md, *The comparand's casts are S's*), where `Comparand` decided both in C#;
  since the switch (h15) that loading is F's too, main's fold gone with the second reading, and the legality reads none,
  `RenderingFamily.Owns` being a walk for an opaque term and, until h26, a `UUID` cast compared with a parameter, and
  `ReadExactly` F's `Exactness` ruleset (G10).
  `Membership` still reads an `OR` of equalities as an `IN` over literals alone, so an `OR` of cast numbers stays a
  disjunction of atoms: sound, and wider to weaken. A raw reading, and a typed one no row names, compared with a cast
  number is a comparison with no atom, where the fold left it opaque.
- **The foundation's F3 rows wait on their groups** — *each group's, G2 to G8.* f345 reads the prose rows' cells into S
  (DESIGN.md, *The foundation's cells, roles and case mapping*); G1's rules read `parts`, `moves`, `storedas` and
  `truncates`, each set's parting bands are its own comparators', and the leaf, the lifts and `StoresSpelled` read what
  S derives (DESIGN.md, *Character bands and the stored spelling, S's (G1)*). G3's rules read `pairreads` and
  `readerorder`, whose `reflexive` and typed `itself` rows g234 measured (DESIGN.md, *Answer roles, pairs and failure,
  S's (G2, G3, G4)*), and G7's `calcitereads`, `calcitebands` and `testkinds` (*Calcite's readings as rows (G7)*).
  G8 reads `boxof`, `seesthrough`, `boxnull` and `testreads` (*Boxes, one-place tests and `LIKE`'s brackets are cells
  S's rules read (G8)*); `structureonly` is the `query` reading's `calcitereads` since h15,
  and `measuredcast` on the cast targets' (below),
  and G6 the D class's `Defined`, which no row states yet. Rows still owed: the emulator's stored escapes (U+0000 stored as U+FDD0 followed by `0`, U+FDD0 escaped) as `storedas` rows of its own, where
  `Service.NulEndsWhatReplaceAndContainsRead` and #246 say them in prose. A cast of the text to `VARCHAR` or `CHAR`,
  or of the raw value to `CHAR`, owes none while the loader writes none: no row names an evaluator for one, so it reads
  nothing (DESIGN.md, *Which evaluator reads a reading is its rows'*); a cast of the text to an unbounded `VARCHAR` is
  the text itself to the loader, and one to `CHAR` pads or cuts, so its row is a measurement first.
- **A box's miss is a cell no rule reads** — *small, G8's remainder.* `Calcite.VariantEqualsOnlyItsOwnBox` says a value
  equals no literal in another box (`CAST(42 AS VARIANT)` no stored 42, which is boxed `BIGINT`), but S's box rules read
  only a match, so a comparison with a literal in another box is no atom, where it is `FALSE` under `=`, `TRUE` under
  `<>` and null where the value is. A rule that reads two `boxof` rows apart makes it one, beside a row for a returning's
  box, which none names.
- **A test of an item chain, a cast to `ANY` or a field read as text or as a scalar type reads as the accessor it is
  written as** — *done at h15b.* `testreads` is measured in process since rows2
  (`CalciteTypeTestMeasurementTests.EachTypeTestAnswersItsRowInProcess`): the body takes apart a `JSON_VALUE` alone and
  raises over anything else, and since the raises step a raw value in each column and a call are keyed by rows of their
  own that say so, the test atom carrying the raise (DESIGN.md, *A test carries its reading's raise (raises)*). Four
  writings still stand for an accessor the body does take apart: where places are read the loader writes an item chain
  and a cast to `ANY` as the raw value (`CosmosPredicateLoader.Value`, `Cast`), a field read as text as the text
  accessor, and a field of a scalar type, `_ts` among them, as a `RETURNING` (`Field`), so a test of any of the four
  reads that accessor's row, an agreement Calcite never makes. Every verdict resting on one answers where Calcite
  raises, which any answer but a failure refines (decision 2), so none is unsound; what is wrong is the reason, and the
  manual's account of a test over them (Appendix B.5). No census line S reads holds one: every test it reads is of a
  declared field or of a path an accessor in the line reads, and the one test of a cast to `ANY` the census lists is a
  translator test's push, which S does not read. Since h15b the loader writes each apart (`SqlValue.Form`, the shared
  vocabulary's `apart(form, value)`), read as what its reading reads and tested as its form's own `testreads` row says,
  the body raising (`CalciteTypeTestMeasurementTests` measures each writing), so a test of one is the raises step's atom
  and a statement holding one fails as Calcite fails it. No census line holds a test of one, so none is accepted by name
  for the owner's reason; the census's three comparisons of `_ts` over a parameter spell it, `typed($["_ts"] BIGINT
  field)`, their verdict unchanged, and 11 digest lines under each set spell one in the IR alone, sent as at h15. The
  raw value's own row stays for the raw accessor, which the body takes apart.
- **The loader's element guards and cast targets are G8's sites no step schedules** — *done at h15b.* Two branches stood
  for rows with no rule over them yet: the element guards, `HasElement` in the item chain's raw value, a field, an
  accessor's raw value and the cast to `ANY` (`CosmosPredicateLoader.Value`, `Field`, `Accessor`, `Cast`), which stand
  for `Calcite.ItemIsNullWhereNoElementIs` and the raw value of an element no row measured; and the numeric cast targets
  (`Cast`, `TryNumericCastOperand`, the `RETURNING DECIMAL` arm), which stand for `measuredcast`'s rows. Each changes
  F's terms or, read by the shared cast rule over `measuredcast`, F's analysis, so neither is a refactor before h15;
  both move after h15's switch, at h15b, the guards to an element reading S's cells read and the casts to the cast rule
  reading `measuredcast`. The audit's plan lists neither (§3, item 5), and h15's task names `Structure` alone of G8's
  sites. With the guards h15b writes the item chain and the cast to `ANY` apart from the raw value, so a test of either
  raises as the body does (the entry above). `ReaderEdgesTable`'s cast keys are a copy of the same rows
  (`cast:VARCHAR:raw`, `cast:BOOLEAN:text`, `cast:INTEGER:text`, `cast:BIGINT:text`, `cast:DOUBLE:text`), and which cast
  readers have a key licenses four things: a cut, `RenderingFamily.HasEdges`, `CosmosRendering.ReadReaderKinds` and the
  templates' rows. They equal `measuredcast`'s rows, which `RenderingTheoryTests.TheEdgesTablesCastsAreTheMeasuredCasts`
  holds; the keys move with the cast targets, derived from `measuredcast`, and the edges stay data per type. Since h15b
  both are rules over cells both graphs read: the guards are gone, a path's term saying whether it holds an element
  (`noelement`, `haselement`) and a raw value of one written apart or in a column reading the element reading, which no
  row measured (`PredicateVocabularyTests.AReadingWrittenApartIsItsReadingButToItsTest`); the pull request after 3A
  measured an index's raw value and reads the raw accessor of one as a path's (DESIGN.md, *An element's raw value is a
  path's*); and the cast targets are gone with `TryNumericCastOperand` and the `RETURNING DECIMAL` arm, the loader
  writing a conversion of the text or a raw value by its target type, the shared cast rule reading one a row measured
  (`measuredcast`), and the edges table deriving its cast keys from the same rows (`ReaderEdgesTable.Of`), each with its
  target type's edges.
- **`Portable` reads `_` by no row** — *small, S's.* Each target's `_` is measured over every class
  (`Service.LikeOneOverEachClass`; the emulator at rows2, Azure at run 2): one code point of each as written, line
  terminators and the trimmed class among them, where Calcite's `_` matches no line terminator, so a pattern holding
  `_` over a string that may hold one stays in process, a correctness-fix decline the owner accepted by name. The two
  read U+0000 and U+FDD0 apart (the emulator as the two units it stores), so their rows differ, and a set reads a unit
  by a row only where every target it serves reads it so: `Portable` reads `_` by none, and a pattern holding one is
  unread there. A rule reading the classes both rows were measured over alike would read it there.
- **The emulator's `LIKE` matcher is still owed** — *done at h15b.* `CosmosAxiomRows.Owed` kept the emulator's `LIKE`
  cell unread, its reading of a stored escape unmeasured. rows2 measured it for `_`: U+FDD0 and U+0000 are two code
  points each, as the affixes' `storedcodepoint` matcher reads them. Since h15b the emulator's `LIKE` names that
  matcher (`none=storedcodepoint`), its `_` read over the classes it matched as one code point of the stored spelling,
  so one `_` misses either escape and two match it (rows2's `a__b`), and `Owed` is empty. No digest or census line of a
  `LIKE` moves for it: the corpus's patterns beyond one affix, `_ike_`, `_prin_` and `A__B`, run over strings that may
  hold U+0000 or a line terminator and stay in process as at h15, and the two emulator statements in the census that
  hold an affix call and move do so for another conjunct, the call byte-equal.
- **A type's limits are a C# table** — *small, with the type's range read from Calcite's type system.*
  `PredicateAtom.IntegerLimits` names the four signed integer types' limits, and three methods read it: `Reading.Named`,
  once for each of the typed and parse evaluators, which apply the limits where their rows state a mode read within the
  type (DESIGN.md, *How an evaluator reads a value is its rows'*); the edges table's cuts (`ReaderEdgesTable`); and
  `RenderingTheory.RangeOf`, from which the rendering graph's `typerange` is assumed. They are Calcite's limits, but no
  row pins them, and a type the table does not name, an unsigned one among them, has none. The fix reads `typerange`
  from Calcite's type system, pinned by a row measured through the bind's own conversion, has every reader read it and
  deletes `IntegerLimits`, so that a type's limits have one source; the four signed types' plans stay byte-equal.
- **A constant stands beside the rows that state it** — *small.* The integer typed readings' and the decimal parse's
  rows state that a double holds every integer up to 2^53 (`ExactTo`), and the evaluators read those rows (DESIGN.md,
  *How an evaluator reads a value is its rows'*). `PathCell.OwnDoubles`, the same magnitude, is still read beside them,
  where a cell's integers are each their own double: by whether two number cells may tie (`PathCell.MayTie`); by the
  order of two numbers on a pair cell (`PathCell.Pair.Compared`, through `Representable`), which a pair atom's
  comparison of two scalars (`PredicateAtom.Scalar`) and the service leaf (`ServiceLeaf.Sides`) read; and by the edges
  table's `BIGINT` cuts (`ReaderEdgesTable`). The tie, the service leaf and the cuts are read where no evaluator is. It
  is a fact of a double rather than of a reading, and `CosmosAxiomsTests.TheModesRowsReadBackAsWritten` holds the
  constant equal to every row stating it.
- **`RETURNING FLOAT` is read as raising over every number** — *small, precision.* The measurement of
  `Calcite.ScalarsCompareByValue` shows it answering numbers written with a point, as `RETURNING DOUBLE` does, but no
  row states that it raises over digits alone (`RaisesOverDigits`), as rows state of `DOUBLE`, so the typed evaluator
  reads it as raising over every number, and a cell over a stored 1.5 answers a raise beside the truth Calcite gives.
  The test oracle reads it so too: `IrEval.Returning` raises over every number under `FLOAT`. The fix states the mode of
  `FLOAT`'s typed evaluator on that row and on `Service.IntegralNumbersReadBackAsHeld`, as `DOUBLE`'s is, and moves
  `FLOAT` to `DOUBLE`'s arm of `IrEval.Returning`, which raises over a number written as digits alone and reads one
  written with a point as its double, since a check against the oracle's `RETURNING` alone would keep a raise the fixed
  cells no longer answer; it changes what a cell answers, so it is a change of its own, checked against Calcite in
  process.
- **No row names a refinement or a band of a service outcome** — *small, the rows' half of F1 and F2.* f12 gave the
  keys the columns (DESIGN.md, *The foundation's rows*): `CosmosOutcome.Band`, the classes `replacement`, `escape`,
  `unpaired` and `lineterm`, and `CosmosFunctionOutcome.Value`, which `REPLACE`'s search and `SUBSTRING`'s length name
  since fix6. Each other needs a measured cell before it moves an image: `Contains/String/nul` under Azure, `REPLACE` and
  `CONCAT` over U+FFFD and U+FDD0 apart from the high band, a window over an unpaired surrogate, `SUBSTRING`'s start
  below or at least 1, a count's sign. Run 2's findings land as these cells.
- **A claim carries the five classes, not their refinements** — *small.* The pattern reader computes which refinements
  a pattern excludes, but a claim states only the five, read closed (`JsonValues.Closed`), so a pattern holding high
  characters but not U+FFFD is stated as holding U+FFFD. A claim carrying refinements gives it back once a row reads one.
  Since g1's fix round `Service.LoneSurrogateIsStoredAsReplacement`'s `storedas` is keyed by `unpaired`, so a path a
  claim states holding the surrogate band is read as holding an unpaired surrogate too: under Azure a pattern holding
  the high band reads no string of a range of it, though a point holding pairs alone is placed and matched as written.
- **The emulator's concatenation rows part over a stored operand it answered as Calcite's** — *small, after h15.* Since
  g1's fix round a literal is keyed apart (`FunctionKey.Literal`), so the emulator's `Every` rows of `CONCAT`, `||` and
  the concatenation that reads a null as empty, and `REPEAT`'s subject row, speak of a stored operand alone, which
  `EachStringFunctionAnswersItsRowByBand` measured answering as Calcite's over U+0000 and U+FDD0; the rows still say
  `Fails` and `Differs` there, as they did while a literal shared their key, worse than measured. Read as measured, a
  concatenation over a path that may hold either would push on the emulator and move its digests, so it waited for the
  switch (h15), and is a step of its own now: the emulator's digests move with it.
- **The translator's writer names the operands it sends in the stored spelling** — *h22, h37 and h42, with the writer.*
  Under a set S says stores a spelling, `CosmosRexTranslator` sends `REPLACE`'s search, `POSITION`'s needle, a
  comparison's value and a `LIKE`'s affix argument as `EmulatorStoredText.Of`, by function name and ordinal, and refuses
  an escaped constant anywhere else (`WriteCompared`, `Sent`, `WriteNamedFunction`, `WriteFunctionCall`). S's printer
  spells every literal by its set (`RenderingPrinter.Place`) and its operand-keyed rows refuse the rest, so where both
  admit a call they spell it alike. It goes with the writer, which h16 found still reached from a parameter's conjunct,
  an opaque term's (until h42) and a column (until h37), so no share of it went at h16; since 3B's switch a parameter's
  conjunct reaches it only beside the `UUID` arm (until h26) or an opaque term (until h42).
- **The bridge still refuses a containment over U+0000 on the emulator** — *h37 to h42.* The translator's
  `CosmosFunctionSpellings.Refusals` refuses a containment `LIKE` over a path that may hold U+0000 on the emulator as on
  Azure, which no emulator row says, `Service.EmulatorContainsReadsPastNul` measuring it read past U+0000 there (rows2); reading the rows would push such a `LIKE` there and move the digests. It reads
  `StoresSpelled` as S derives it since G1, and goes with the translator bridge's other copies of G1's decisions
  (`Refusals`' case-mapped, searched and stored records, `LikeRefusal`, `IsPrefix`'s stored branch) at h37 to h42, S
  carrying each.
- **S's generate mode has no folded affix** — *small, a step of its own after h16; the owner's to place.* S answers
  which case-insensitive affix a `LIKE` over a fold is (`foldedas`), and the translator writes it
  (`RenderingOracle.FoldOf`), a bridge question of its own; S's affix printer offers no such candidate yet. Since
  review 3 `foldedas` holds one candidate per test that says the pattern and keeps the cheapest by `Priced`, as the
  `WHERE`'s affixes do, so the form the step reads is S's choice, not a C# one. Since the
  switch (h15) a filter's `LIKE` over a fold is S's, so where the fold is proved it is sent as the test over the fold's
  call, `CONTAINS(UPPER(c.a), @p0)`, where the translator sent `CONTAINS(c.a, @p0, true)`
  (`ALikeOverAPathDeclaredAStringPushesExactly`): the same rows, the fold computed at the service and no index read for
  it, a respelling no digested statement holds. The candidate, its form read off `foldedas`, is a new form rather than a
  deletion, so h16, which deletes, left it: it lands as a step of its own, and the bridge's question goes with the
  bridge (h37).
- **The Rex builder writes no comparison of two paths** — *small, with the first weakening that holds one.*
  `RenderingRexGrammar` holds no `ComparePaths`, so a pair's form is exact or nothing, never implied, and a weakening
  holding one is not built. S owns a pair since the switch (h15), and none of the pull request's 915 weakenings holds
  one (line 13), so the grammar's row and the builder's arm, held by the printer's round trip, land with the first that
  does.
- **`DECIMAL` and `REAL` read no value claim** — *small, a measurement each.* Since 3B a pair of two numbers is parted
  by value and by double and placed by the value both readings compare it by (`Calcite.ScalarsCompareByValue`), but two
  numeric readings claim none: `DECIMAL` reads a number's text exactly where the service compares its double, and
  `REAL` compares floats where the service compares the double it holds or is sent. No order proves two of them
  compared, nor one compared with a parameter, which the rendering graph reads as a pair since 3B. A claim each waits on
  its measurement: how a `DECIMAL`'s exact text meets the service's double past a double's digits, and how a `REAL`'s
  float meets a double. `TINYINT` claims its unsigned order, which proves its equalities over a path declared an
  integer, a number whose `minimum` is 0 or more or no number; an ordering of one against a parameter, which compares
  as an unsigned byte in process and by value at the service, is computed in process, and so is an equality over
  another path.
- **A `RETURNING` of an integer type compared with itself is sent over a number it reads none of** — *small, a row and a
  reading; older than 3B.* S places one reading compared with itself, `x = x` or `x < x`, by the reflexive order on its
  diagonal, beside the reading's raise, which decision 2 sets aside, so it is sent as the property compared with itself.
  Calcite plans such a comparison as the value's null test, true or unknown under `=`, `<=` and `>=` and false or
  unknown under the rest: through a text cast to `INTEGER` or `BIGINT` it tests the text, so the placement is right
  there; through `RETURNING INTEGER` it tests the `RETURNING`, failing under `=`, `<=` and `>=` on every row holding a
  number it reads none of (3,000,000,001, 0.5), where the service answers. Two readings compared raise alone where a
  side reads no number (3B). The fix reads one value compared with itself as Calcite plans it, through a row measuring
  it for each reading.
- **The column reader has no reading of its own in the IR** — *medium, and it touches plans; decision D12.* `typed:T` is
  `RETURNING` and a column the reader types at once, and the cells read the union, which is sound for both and costs two
  verdicts above: a bound one off under an int, and X2's structure. Under decision 2 it also sends what Calcite fails on
  for every document, where the column reads numbers the `RETURNING` does not box: two typed accessors compared, of
  `SMALLINT`, of `BIGINT` over integers within an `INTEGER`'s range or of `DOUBLE` or `FLOAT` over integers (3B), and
  one `RETURNING DOUBLE` or `FLOAT` over integers compared with itself (`docs/23`); and it answers where Calcite fails
  on such a `RETURNING` over integers selected, grouped, ordered or aggregated, an ungrouped `SUM`, `AVG`, `MIN`, `MAX`
  or `COUNT` among them: `SUM(JSON_VALUE(c."DOC", '$.n' RETURNING DOUBLE))` sums `(IS_NUMBER(c.n) ? c.n : null)`, which
  the column reads as doubles. Giving the column its own reading changes F's terms and the oracle's memo keys, which
  Stage 1 promised not to touch.
- **M22's `Window` half is caught by its loss** — *small.* Dropping `NOT IS_NUMBER` from `Window` at `Pos` leaves a form
  keeping fewer rows than Calcite, which is never a weakening, and the gate declines it without a refutation row; what
  shows is the guarded weakening the switched tip holds and the plant does not. `KindRestrictedNumber`'s half is refuted
  at the string 50. A refutation recorded for an under-approximation at `Pos` would pin both alike.
- **The `CASE` recall's texts are reconstructions** — *recorded.* 4b65754's probe output for P7, P8, P9 and P18 was not
  kept; each text is rebuilt from its cause (C, the condition written completed; D, `IS NULL` over a comparison) and
  held on a service to keep the rows that commit's pushdown kept among documents 1 to 7 (`ACaseOnTheService`).
- **Two atoms of one path refute no junction** — *small.* A refutation composes across a junction only where the sibling's
  path lies apart from the refuted one (`disjoint`), so an atom refuted beside another of its path leaves the check
  unproven. Partitions 1,428's `NOT (category < 'bikes')`, a second round's beside `category IN ('bikes!', 'shoes')`,
  was refuted at its own position on a string holding U+0000, which the emulator orders as stored; read beneath its
  stratum, where the category is one of the two, it is not. Evaluating such a pair on the path's own cells, as one atom
  claiming both is, would decide it.
- **A path beneath a declared scalar imports the top in round 1** — *small.* `D0` writes a row only for a path the
  declaration mentions and holds a term of, so an element or a child of a declared path, or one beneath a declared
  scalar or a closed object, defaults to anything, counted constrained, and a refutation over it only warns. The facts
  graph reads such a path through a mention child (`JsonContexts.Mentioning`), which the importer could read instead. No
  check met one: every default in the run is open.
- **F does not read the cell readings** — *medium, and it touches plans.* `PredicateAtom.OnCell` is exact where `On`
  is coarse: a scalar against a literal, a typed number by its double, the raw reading's raises, `RETURNING DECIMAL`'s
  rendering. Only S reads it. The facts graph deciding from cells would close the coarse readings' gaps above and decide
  more, and would change plans.
- **The error policy has no strict form** — *small.* Decision 2 sets aside a raise beside a truth in every allowing box.
  A strict policy — Equal only where Calcite never raises, Implies keeping the cells it raises on for the recheck — is
  neither defined nor loaded, and would not compose through `AND`, for the reason a service failure does not. A rewrite
  that needs it, as #162's temporal rewrites once did, designs it.
- **A number compared through a cast or `RETURNING DECIMAL` weakens to presence, P6 among them** — *done at h15 for a
  numeric cast within 2^53; the rest waits on S declining some guarded pairs (above).* Both readings parse a string Calcite then compares
  where the service compares none, so no accessor of the conjunct writes `c.price > 50` as the form means, and
  `rex-writable` admits no such member: K's numeric windows (C2, not built), the 21 weakenings the review of PR A found
  tighter through one and P6's C4 `IS_NUMBER(c.price) AND c.price > 50` weakened to presence. No carrier operator,
  re-typed accessor or other way of sending what the Rex does not mean is built. Since the switch (h15) the loader reads
  `IS_NUMBER` and `CASE`, and the Rex builder writes the guarded spelling this entry named, `CASE WHEN IS_NUMBER(x) THEN
  CAST(x AS DOUBLE) > n ELSE FALSE END`, which the filter beneath admits as `IS_DEFINED(c.price) AND (NOT
  IS_NUMBER(c.price) OR c.price > @p0)` (`CosmosPlannerTests.ANumberComparedThroughACastSendsTheGuardedPair`). Against a
  literal past 2^53, and through `RETURNING DECIMAL`, S proves no pair implied beneath, so the split rule pushes the
  presence, the weakening's weaker form (`...SendsThePathsPresence`); RU, never rows.
- **C1 keeps the guards a declaration makes vacuous** — *small, text only.* J deleted `IS_DEFINED` and the type test
  where the facts say the path holds the type (`Guarded`, gone with J at g18); the template always writes them, so under
  such a declaration S's weakening is longer text for the same rows.
- **Strictness inside an opaque conjunct reads values only** — *small, a loss beside J (O7).* J's walk read a
  connective inside a conjunct it could not translate for its truth or falsity, `AND` true needing every conjunct's
  paths and `OR` false every branch's (`CollectPaths`, gone with J at g18); S reads the conjunct's top call and its
  operands as values, and no connective is strict, so `(a = 1 AND UPPER(b) = 'x') <> FALSE` weakens to nothing where
  the walk kept both paths. RU, never rows. Reading connectives at a position inside the term would retire it, with
  type tests and `LIKE` in the IR.
- **The shadow's sites read the flow's arm** — *done at g17.* The arm is gone, and the sites ask S unconditionally but
  in a schema a test made with S off (`CosmosReasoning.RenderingOff`), read once a statement and at a `toRel`. At g17 S
  off was a flow arm; the switch's review moved it onto the schema, so no arm of the shadow's reaches `main`.
- **What g17 deleted** — *done.* The shadow's arm and observer, the split rule's `Shadowed` and `projecting`, the
  statement's record of whether its admission took S's answers and its sets beside its own; the bundle hook, the sets
  asked beside and the plants G9, G11 and G12 read moved to a test schema's probe (`ICosmosRenderingProbe`). The
  production and test lines are in the pull request's measure report.
- **What g18 deleted** — *done.* J, the split rule's own weakening, which nothing had called since g17: 933 lines,
  with M11's site and its value in the translator's faults (`DESIGN.md`, *J deleted*).
- **What g19 deleted** — *done.* K, `CosmosNumericWindow`, 191 lines, its `TryConstantNumber` moved into the loader (44),
  and J's two helpers in the translator, `TryRenderedTextValue` and `TryParseRenderedNumber` (63), with
  `TryNumericCastOperand`'s saturation and rounding outputs, which only K read (`DESIGN.md`, *K deleted*).
- **What g20 deleted** — *done.* The translator's fault plants, M1–M10, X1 and X2, which no test had planted since the
  switch: the enum, the flow's arm and the thirteen sites that read it, 109 lines (`DESIGN.md`, *The translator's fault
  plants deleted*). Spec §3.5's deletions are done; what the translator still decides beside S is Stage 3's (site W's
  gate and the translator over the IR, above and below).
- **The unnest rule asks its element filter under a placeholder alias** — *small, before the IR reads a path under a
  traversal's alias.*
  `CosmosUnnestRule` asks whether the element's filter renders over a binding whose element is `t`, any alias not the
  container's, and implementation binds the alias it allocates, so `CosmosFilterStatement.Of` finds no statement and the
  filter admits again at implementation (three statements a pull request: `Unnest.FilteredElement`, `Unnest.TwoArrays`
  twice). The translator answers alike, and S owns none of it while a path under the unnest's alias is opaque in the IR
  (`CosmosDocumentPaths.From`, which reads an element of the root's path since the switch, h15, and none under another
  alias), so `ImplementationNeverAdmitsAgain` holds the rule for statements with an owned conjunct. Once the IR reads a
  path under the alias, the rule asks under the alias implementation binds, or the statement is found without it.
- **The printer binds the number a form holds, not the type Calcite gave its literal** — *small, for g16's rehearsal.*
  A number compared through a reading Calcite types approximate (`RETURNING DOUBLE`) is bound by the translator as a
  double and by the printer as the decimal the form holds, and a decimal's scale (`30.0`) is not in the form: the same
  number to the service, but another parameter in the plan digest. Of the same-form conjuncts, 2 of 158 a pull request
  and 8 of 275 at the gate are such, all J's re-typed text-equality number branch, which the switch stops pushing (O7,
  loss 1), and none differs in scale, since no literal of the corpus or the inputs has a trailing zero: of 16,285
  random literals the loader reads, 1,376 bind another scale (`30.0` as `30`, `100E-2` as `1`), the same value and type.
  The rehearsal's listing holds no statement whose literal carries another scale, and its 23 respellings by parameter
  are the same values bound in another order (R5), so the printer was not changed at the switch. Should a literal with
  a trailing zero reach it, `Print` takes each comparison's reading beside the form, from the conjunct's IR, binding a
  number compared through an approximate one as a double and a decimal at its literal's scale: about 15 lines.
- **The reader reads no `IN`, bare path or constant** — *small.* `CosmosSqlFormReader` reads each as opaque, so the
  printer's round trip cannot hold one; S chooses none (no template proposes an `IN` until N4, and S lifts no
  constant), and their spelling is held by a unit test alone. A template that proposes one brings the reader with it.
- **The printer reads its fault switch at each node** — *small, O4's inventory.* `RenderingPrinterFaults` is read, one
  `volatile bool`, for each path name, `NOT` and junction a print writes; since the switch implementation prints every
  form S chose, so the count of inert sites O4 accepted grows by those reads, unmeasured beside a plan's own time.
- **A path read only through a view's typed column has no raw value** — *done at h15b where the input holds the
  document column.* The translator writes a cast to `ANY`
  only over a rendering, so `AccessorsOf` gives such a path none: a string comparison over it builds nothing, and that
  residual's weakening is not pushed (sound, the whole weakening null), and a type test is written over the typed column,
  as J wrote `IS_DEFINED` over it until g18, which `CosmosTypeTestImplementor` cannot take apart in process. No weakening in the
  inputs meets it. Writing nothing there instead leaves 20 shapes S holds implied in the grammar unwritten, against
  "S holds only what the builder writes"; the reader is the same `typed:T` as a `RETURNING`, so the grammar cannot tell
  the two apart. The column's document accessor, where the binding holds one, would give it a raw value. Since the
  switch (h15) the split rule drops a weakening's member the filter beneath does not admit, so such a test, written and
  declined there, fails nothing in process, and admitted it is the service's. Since h15b `AccessorsOf` gives every path
  the conjunct addresses its raw accessor over the input's document column (`Retyped`), and a type test is written over
  that; where the input holds no document column, a weakening holding a test of the path is not pushed.
- **A typed reading compared with a fraction keeps no presence** — *small, O7's loss 5 until Stage 3.* Calcite compares
  `RETURNING INTEGER >= 2.5` through a cast to `DECIMAL`, which the loader reads no reading of (it reads a numeric cast of
  text or a raw value alone), so the conjunct is one opaque term with no path, and S proves no weakening where J keeps
  `IS_DEFINED`: J's was unproven to S, the listed loss (`RenderingInputs.CastOfTyped`, a check-run input, held it in
  line 13b until that line retired at g17). RU, never
  rows. The loader reading such a cast as a value would give the strictness rows presence; it changes F's terms, and so
  plans, and lands with D12, the typed column's own reading.
- **Tests that held J's or the translator's reasons** — *done at the switch.* Each was restated over S's behaviour —
  the weakening held to the conjunct's rows, a respelling or a gain pinned as S writes it, a loss named by its O7 or O2
  class — and none by changing S: the planner's and the declared facts' SQL-asserting tests, the stratum test, the
  reader's order test (its `u > 'a'` sent on Azure alone), the translator's mutation line (retired; its faults live in
  S's plants), recall's replay (no translator fault reaches the statement), the weakening checks and the corpus's wholly
  pushed list (`Filter.DeepConjunction` joins it, P9). One respelling stays: where a weakening holds an `IS_NULL` the
  loader reads as opaque, the translator writes the whole Rex and guards S's guarded member again — the same rows.
- **The grammar's round trip costs a leg seconds** — *small, O5.* `EveryWritableShapeRoundTrips` took 9.3 s at 100 %
  load in a process of its own, S defined (1,138 shapes; a generate bundle an accessor and set, and a check bundle a
  claim, a comparison's once a set). Line 32 reads it in the leg's wall time. If PR C's legs pass O5's budget, an atom's
  claims go into one check bundle.
- **The determinism test asks S, and costs a leg about 23 s** — *small, O5.* `TheDigestsAreDeterministic` builds its
  harness schema's oracle and asks S over the corpus twice, both passes over that one schema, sites A and W, for line
  26's `RepeatsOpenNoBundle`: 31–33 s against 8.5–8.9 s at `main`, at 82–100 % load, hidden on 8 threads by a longer test
  beside it. O5 priced it at +0 to +1 s. Line 32 is read from the whole-suite rehearsal and the pull request's own CI
  against `main`; past the budget, what is left to cut is the harness schema's own build, defined from the definition
  the process has already read, never a graph another schema built.
- **Conjunct filing stays a lever, not taken** — *small.* §6.3 takes it if the 5–7-condition shape or the hierarchy's first
  plan reads above its pass line on the build machine at low load; at 100 % load S's wall time crossed both while its
  thread time held them (the measure report). A reading at lower load decides it. Filing each conjunct's answer under its
  own key cuts the first plans of the statements Volcano splits.
- **A later plan over a new data source is a first plan** — *done at g15r: line 30 restated (owner, 2026-10-27), the
  content-keyed memo withdrawn.* Connections that share a data source, pooled or owned, plan against one schema and its
  containers, so any later plan reads what a kept connection reads; a new data source, a root rebuilt after an idle
  prune or `ClearPool`, and each connection under `Pooling=false` are new schemas, whose first plans are lines 29b's and
  30's first. The line's earlier "fresh connection" built a data source and containers per connection, a new schema each,
  which only a memory shared across schemas could hand hits (2.4–5.0 ms at the median, 10.2 and 34.9 ms outliers, at
  67–85 % load); a memo keyed by the declaration's content would be that, a process-wide learned cache, which the schema
  rule excludes. `TheHierarchyIsWithinItsLine` now plans over one data source, a `CosmosSchema` added with `AddSchema`:
  at g15r (Release, net10.0, 100 % load, three runs) the first plans over a new data source, its schema's build
  awaited, read 182–757 ms of S, and the later plans, over five new connections and five on one kept connection,
  0.85–3.14 ms at the median and 6.07 ms at most, opening no bundle.
- **S's first build in a process is the registry's first read** — *small.* Started at a schema's first plan, as the
  switch does at a table's first `toRel`, the build ran beside the first plan, whose first question waited
  94–251 ms with none declined; the registry read is most of the build (2.4–5.6 s at 100 % load). Paired with S off, the
  first plan's wall time differs by −0.47 s over fifteen pairs, against line 29's 0.5 s and its 1.0 s kill; one run of
  five read +1.21 s. The registry's first read is where to cut, should a quieter host show the build in the plan. The
  registry's rows and the definition read from them are fixed facts and stay once a process (`CosmosRendering.Definition`),
  and so does the S `CosmosRendering.StoresSpelled` reads each set's spelling off (`RenderingTheory.SpellingOf`, G1),
  built from them on first use beside every schema's own, about a second in Debug, which the end-of-plan evaluation weighs;
  each schema object builds its own graph from them at its first plan, so a schema made in a warm process pays the warm
  build off its planning thread, its first plan waiting at most 5 s. Line 29 reads the cold case, line 29b the warm one:
  at g15r, ten new schemas in a warm process, alternately with S writing and without, read 459–497 ms more wall time at
  the median over three runs (pairs 337–708 ms) at 100 % load, against 29b's 0.5 s and its 1.0 s kill; with the build
  awaited first, S's own time in the plan was 15.2–22.6 ms at the median. So `CosmosSchemaFactory.create` does not warm
  before it reads the containers' definitions. At g17 line 29b read over its pass in three runs of three, 519–663 ms
  against 500 and under the 1.0 s kill, at 100 % load, S's own time 14.9–18.7 ms once built; and again at the switch's
  review, S off then a schema's, 502–647 ms (pairs 449–1003 ms), S's own time 16.2–28.2 ms, with line 29 at −188 ms. The spec takes the warm in
  `create` where 29b reads over; 29b's harness makes its schemas without `create`, so that warm cannot move its
  reading, which is the warm build (1.2–1.3 s) sharing a saturated processor with the plan. *For the owner:* (a) add
  the warm, about 3 lines, overlapping the build (defined and settled in 329–405 ms, hashed in 78–164 ms) with a
  factory host's definition reads — the spec's condition, and an improvement for those hosts, not a fix for 29b; or
  (b) leave it, as decided at g15r. Neither is the proper fix for a new schema's build, which is R1's frozen theory
  shared between schemas.
- **The thread clock stays beside the wall** — *small, decided 2026-10-27.* `ThreadCpu` (80 test lines) and its plumbing
  in the cost instrument (about 9 production lines) read S's own processor time beside each wall reading: the only
  evidence that separates a busy host's stretch from S's own cost, on which lines 24, 25, 29 and 30's crossings at 100 %
  load are judged. It survives g17 with the cost instrument.
- **An answer's size is read off the heap** — *small.* `InterningPerBundleIsCounted` reports the heap grown over the
  corpus's answers remembered, divided by their count: an upper bound, since F's contexts and Calcite's caches grow beside
  them. Measuring an answer's own graph of objects would read §6.1's estimate of 1–4 KB an entry exactly.
- **A successor's failed build is retried, not fatal** — *small, for the owner.* Spec §6.2 makes a definition that
  throws S's end for the process: the rows are fixed in the assembly, so every schema's definition would throw alike;
  that holds of the first definition alone. A successor's build is one schema's graph's, the same definition built once
  already, and fails only for want of memory or the like, so the current generation answers on and the next build starts
  10 s later (`RenderingGraph.DefaultRetry`). If it fails for ever, S answers from the current until it runs out, then
  declines as unavailable but for remembered answers (O8).
- **A first build that fails for want of memory ends that schema's S** — *small, for the owner.* A definition that
  throws throws for every schema alike (`CosmosRendering.Definition` is read once and keeps what it threw), but a
  first build that fails after the definition returned — memory short, say — leaves that schema's S unavailable for
  its life, which for a schema added with `AddSchema`, or a host's own data source, is the process's. Retrying it
  after `DefaultRetry`, as a successor's failure is, would keep a passing failure passing.
- **S's state was the process's, not the schema's** — *done.* `CosmosRendering.Oracle` was a static whose generations
  interned every question's values, whose memo kept 4,096 answers, and whose importer kept every node's readings in a
  static table: all learned, all living for the process, against *A rebuilt root leaks its client* and chapter 6. The
  definition stays the process's, being fixed facts (`CosmosRendering.Definition`); the oracle, its graph and
  generations, the memo and the readings are each schema object's, on its `CosmosReasoning` beside its
  `JsonFactGenerations`, made with it and built when first warmed or asked, which nothing in planning does until the
  switch. Unbound metadata reasons in nothing. Left for the switch, which warms it: line 29b, the first plan on a schema
  made in a warm process; CI's builds, one for each test schema that asks S; and what a schema's S holds once filled,
  below.
- **S's frozen theory is built once a schema** — *medium, Eggnog's.* Every schema object builds its own S from the
  one definition: Eggnog 1.1.1 interns a child scope's values into its graph, whose pools are permanent and shared by
  every scope (`ValueStore`), and counts every scope's ids and epochs on the graph's (`GraphUsage`), so a frozen
  theory shared between schemas would share what each schema's questions taught it. So from the switch, a schema made
  in a warm process will pay the warm build (352–1,832 ms at 85–100 % load, 598 ms quieter) once S is asked, and hold
  its own generation; nothing in planning builds S before then. Built, a generation is 4.4 MB and 4,625 interned
  values; after 4,096 distinct questions, 32.6 MB more and 122,153 values, about 280 bytes a value, where the memo of
  their answers is 3.6 MB, 0.9 KB an answer (`CosmosReasoningTests.ASchemasGraphsCost`, Release, net10.0, the machine
  at 100 %). Its successor is built at 800,000 values, so at that rate a schema's S nears 200 MB first (extrapolated,
  not measured), and two live while the successor builds: once a process before, now once a live schema. Scoped
  interning with child-local ids and epochs, or a seal or tenant API that lets graphs share a frozen root nothing can
  enter, would let every schema share one: a root nothing enters is a fixed fact (owner, 2026-10-27). Until then,
  hashing the theory once a definition (70–143 ms of each build) and loading the settled rows are levers that are
  fixed facts too; retiring a generation sooner, or interning a question's literals by the vocabulary, would bound the
  rest.
- **Schemas built at once pass the wait on a busy host** — *small, for the owner.* Schemas made at once build at once,
  each on a dedicated thread, and a first plan waits at most 5 s for its own schema's build, blocking the thread it
  plans on. Measured at the switch's review (R2; Release, net10.0, eight logical processors other work kept at 100 %),
  N new schemas planning a filtered first statement at once in a process that had built one: N = 4 declined none in
  three runs (builds ready 1.1–2.0 s); N = 8 declined 3 of 8 in one run of five (ready 2.0–10.0 s); N = 16 declined 10,
  1 and 9 of 16 (ready 3.5–15.9 s); each declined plan waited 5.0–6.3 s, read the container and counted `unavailable`
  once. In a fresh process the builds were ready past 5 s but no plan declined, Calcite's own first plan taking longer.
  Ten or twenty schemas planning no filter in a loop left 5–7 builds running, and the next filtered first plan still
  waited no more than 1.0 s. Options: (a) a process-wide gate on builds — a stopgap holding no learned state, which
  orders the builds rather than giving them more processor, so it changes which first plans decline more than how many;
  (b) the warm in `CosmosSchemaFactory.create` above — a stopgap that overlaps one build with its reads and does nothing
  for many at once; (c) R1's frozen theory shared between schemas — the proper fix, unscheduled, on Eggnog's interning.
  Until one lands, each such decline is O8's accepted cost, and the counter shows it (docs chapters 19, 20 and 22).
  `Pooling=false` connections opened and closed in a loop, with the thread pool's queue beside, are not measured.
- **Line 32 is read from the pull request's own CI run** — *small, at PR A's measure report.* O5's budget is whole-leg
  wall time against `main`, every leg: the build reports timed `Facts.Rendering` alone on this machine (+5 to +33 s,
  with 18 to 41 s between two runs of one binary), and the new tests outside it add about 12 s cold. The slowest leg,
  osx-x64 net8.0, ran 2.4 times linux-x64 net10.0 on `main`, so its increment is the one to read; past the budget, O5's
  levers (`Portable` reported at the gate alone, among them).
- **A junction root's Unproven names no refutation** — *small, diagnostic.* Generate mode composes no refutation, so
  `ReadBest` on a junction with no exact form gives no reason. An atom's names its least refuted cell.
- **A test's schema probes admission** — *small, kept.* What the shadow's observer handed production's sites and was told
  of them, but for the comparisons with the translator, is a test schema's probe (`CosmosReasoning.Probe`): the sets a
  statement is asked under beside its own, each bundle S opens, and G9's, G11's and G12's plants. G11 and G12 plant
  where they act, the node a round's conjunct is stated beneath and the reading precision `StratumFor` reads: planted in
  `CosmosOracle.RenderedFrom` G11 never reaches S, which G11 itself shows, so the TODO's plan to plant there falls.
  Production's reasonings hold none, and a statement reads it once.
- **Line 6's floors count conjuncts, not which** — *small.* Each input holds at least the conjuncts it sent exactly at
  the switch under each asserted set, so a conjunct lost beside one gained in the same input passes; `sent.tsv` lists
  each conjunct with what it sent, so a floor by statement digest would hold which, at a few test lines.
- **C6 lists the forms over a path the service sets apart** — *small.* A form over `id`, the partition key or a system
  property cannot be run over the document drawn, since the fixture writes `id` and the partition key and the service
  `_ts`; each is a row of `conformance.tsv` with why it was not run (32 a pull request, 52 at the gate at g15; at the
  gate since the switch 56 under `Emulator`, and 72 under `Production` on the probe account's run of 2026-10-28, which
  ran none of them on Azure either), every one a spelling the translator writes alike. Writing each such document in a
  partition of its own, under the `id` drawn where it is a string, would run those reading `id`.
- **The answers a statement's terms keep live as long as the terms** — *small.* Kept by the oracle, set, theory and the
  question's name by content, in a weak table keyed by the terms object, which F's memory of statement trees bounds
  (its least recently used out first: 256 statements a theory, one theory a declared container and one for those that
  declare none), not §6.1's 4,096 entries of the oracle's memory. So a schema can hold more answers than its memo, at
  4.5–5.2 KB each, where the memo has let one go: a probe whose memo kept 16 held 120 after 120 statements over two
  declared containers. Keying the table by the memo's key and re-reading the memo would cap it at 4,096, but hand a
  statement of the same terms a later answer to its question where the memo let the first go, so it is not done; docs
  chapter 19 says what a schema holds. G9 plants the name without the
  opaque readings, which two statements of one digest can part in; the conjuncts', junctions' and strata's parts are
  digests and node names, which no two questions of one statement's terms share.
- **A generate weakening folds every implied member** — *small, text only.* A leaf with no writable best weakens to the
  `AND` of all its implied forms, so `<> '30'` over text sends five members where one guarded form holds the rest; the
  rows are the same. Pruning a member another implies would be a rule; `ServiceForm.Gathered` decides nothing.
- **P4's orderings are no tighter than J's** — *small, a gain not delivered.* No template excludes the nulls and
  structures C1's string branch keeps, so `>= '30'` weakens to J's form under `Production`, and to presence under
  `Emulator`, where J's branch over strings that may hold U+0000 is unproven to S (O7, listed). A guarded string branch,
  `IS_DEFINED AND NOT IS_NULL AND IS_PRIMITIVE AND (NOT IS_STRING OR c)`, would be a template of its own.
- **Looser weakenings the shadow listed against J** — *small, O7's.* Read off J's verdict at the weakening's key and the
  grammar's rows: J's implied but holding a member the Rex builder cannot write (the text-equality alternatives' number
  branch, C3, and K's windows over a cast), and J's unproven to S (a typed `DECIMAL` window past 2^53, which a double
  near the bound would leave out, and the string branch over strings that may hold U+0000 under `Emulator`). Line 13b
  read them from g15 to the switch, whose listing holds each; it retired with the shadow at g17, J being asked by
  nothing, and P4 is held to J's weakenings as the shadow read them at the switch.
- **A guarded string branch would deliver P4's `>= '30'` tighter under `Emulator`** — *small.* It passes line 19 on O7's
  loss 5; the branch would be a template of its own.
- **The witnesses hold S's plants where one conjunct is wrong at one cell** — *small.* P19, P5, P6 and the `HAVING`
  statement give no witness case for S's plants: generate mode composes no refutation through a junction, so no single
  refuting cell makes a document that shows the statement wrong, and the `HAVING` statement's rows are no ids. Their
  refutations are asserted at the atom; composing refutations in generate mode would give the cases back.
- **G7 plants presence's dual, not the fold's** — *small.* A weakening keeps the cheapest form that weakens it, so a
  fold planted beside the right one no longer faults the bundle, but the definition names no fold a plant could
  replace: the connective a position gathers a leaf's implied forms by is `KleeneTables.Weakens`, S's own row. Naming it
  in the definition, as `Leaf` and `Pair` are, would let one, at a production line or two.
- **A raw accessor compared with a parameter does not plan in the check run's harness** — *small.* `c."$.label" <> ?`
  leaves the parameter untyped beside an `ANY`, so the parameterised residual the inputs gain reads the label through
  the accessor.
- **The in-process judge of an opaque weakening fills typed fields alone** — *done at h15.* `CalciteInProcess` fills a
  field read as text or JSON, a view's column among them, as the reader renders it, so line 1c judges those conjuncts
  too: none is left out at the pull request's size.
- **Past source A's cap no judge draws three or more places set together beside the others absent but by chance, only
  Calcite in process two, and lines 1, 2 and 1c none apart** — *small, source A's.* Source A draws every combination of
  the values it draws for a bundle's places where there are no more than its cap, and otherwise the *i*-th value of each
  place beside the *i*-th of every other, then draws at random. Line 13 adds each value set alone beside the others at
  their first (`RenderingDocumentSampler.Apart`), and, for Calcite in process over the weakening's own documents alone,
  each two places' values set together (`RenderingDocumentSampler.Pairs`), which catches a plant writing `IS_DEFINED` as
  `IS_STRING` over partitions 1627's first statement on `{"name":"S","price":true}`, a document no mixed draw holds. A
  pass over those pairs costs about a second or two a weakening that reaches the witness and has none, 6,211 documents
  over 1627's three places. Lines 1 and 2 (`NoGeneratedFormHasAWitness`) and 1c draw no document apart, and `IrEval` and
  the documents drawn for the form sent no two places together. So a weakening can pass that drops a row Calcite keeps:
  at the gate's size, weakenings planted with `G13`'s dropped disjunct passed line 13 though a wider draw (512 of source
  A's documents, each value apart and each pair of places) finds such a row, partition 147's
  `{"category":"Road Runner","name":"Sprint\uD83D\uDE00","price":2}`, three places set, and 267's
  `{"metadata":true,"price":"30"}`, two; whether line 13's pairs now catch 267's was not measured. Neither line 13's own
  documents nor those drawn for the form sent set a binding field a conjunct reads only through an opaque term (`c.id`
  in partition 416): the own are drawn over the paths that term was read as reading, and a binding field is none of
  them. So such a conjunct is judged in process on no document, and one reaching line 13's witness fails. Drawing
  three places set together, or two in the other judges, or apart in lines 1, 2 and 1c, multiplies their documents
  further, which wants measuring.
- **`Tally.Judge` lets one target's missing answer hide another target's dropped row** — *small.*
  `RenderingSoundnessTests.Tally.Judge` reads the targets a set serves in turn and counts a document unmeasured at the
  first that leaves it unanswered, before it reads the next. `Portable` serves the emulator and then the probe account,
  so a row Calcite keeps that the probe account drops is no witness wherever the emulator leaves the document
  unanswered: a string ordered against a literal holding U+0000, which the probe account answers on `{"category":"b"}`
  and the emulator does not. Every judge that calls it over `Portable` shares this, lines 1 and 2
  (`NoGeneratedFormHasAWitness`), the reported proofs (`NoReportedProofHasAWitness`), source C, population D and the
  gate faults among them. Line 13 calls it only over sets serving one target, and its in-process judge and line 1c judge
  each document through `RenderingRexBuilderTests.JudgedInProcess`, where a row one target drops is a witness whatever
  another answers. With every target read before a document is counted unmeasured, lines 1 and 2 and the reported proofs
  print the same tallies at the pull request's size, so the order hides no witness there today; the others were not
  measured.
- **The rewrite test judges a lowering, never a deletion** — *small.* Line 33 holds S's best for each lowered conjunct to
  Calcite's own evaluation of the original, opaque or not; a conjunct the rewrite deleted as implied by the declaration
  is unpaired and counted, and that deletion is held by nothing in S until Stage 3 makes the lowering templates.
- **The switch's listing** — *done at g16.* With S writing, 699 of the gate's 3,492 statements plan otherwise than at
  `main`, each in `Planning/Switch/switch-listing.tsv` with its class, held by
  `PlanDigestTests.TheSwitchChangesOnlyWhatTheShadowListed` (explicit, at the gate): 116 gains, 102 respellings, 208
  weakenings tighter, 61 alike, 18 regressions O2 lists, 187 weakenings looser or dropped on O7's list (4 beside a gain,
  11 beside another conjunct's tighter), and 7 benign — 6 whose weakening's Rex types a literal otherwise with the SQL
  byte-equal, and 1 (`differential 404`) admitted a round earlier, plan and SQL unchanged. Each class is read off the
  shadow's weakening rows for its statement; g16's labeller read a row's first token, an admission's, so 43 changed
  weakenings were labelled respellings and 11 looser ones tighter, until the switch's review relabelled them, the
  hashes untouched.
- **The switch's listing retires after the switch merges** — *done, at Stage 3's first pull request.* The test
  pinned every gate plan the listing did not name to pre-switch `main` by one hash, so once the switch was `main` a
  pull request that rightly moved a plan would have failed it, and nothing regenerated it. It was line 21's evidence at
  the switch's gates alone, and those are recorded in the measure report, so `TheSwitchChangesOnlyWhatTheShadowListed`,
  `Planning/Switch/switch-listing.tsv` and its embedded resource are deleted; the listing stands in the history
  (`git show c0be288:src/Apache.Calcite.Cosmos.Adapter.Tests/Planning/Switch/switch-listing.tsv`). Later plan changes
  are held by `WriteDigests` at a change's parent and tip, as appendix E says. Where the shadow could not read the
  translator's weakening (58 statements), the two were read side by side: an element path (21 dropped, 14 a member
  dropped), `LIKE` (19), arithmetic (4), each O7's.
- **O2's residue at the switch** — *small each, the stage named.* What S declines inside its family, each RU, never rows,
  the conjunct kept in process with its weakening: a typed `BIGINT` compared past 2^53 (differential 348–351, 354, 452;
  D12's column reading); a raw value cast to text (partitions 1372, 1651; the raw reading's cast rows); a text ordering
  over a string nothing keeps U+0000 out of, under the emulator's set (R4; a declaration that keeps it out, or Azure's
  set); a later round whose stratum rests on a coarse reading, read at the root (F reading the cells); and an inner
  filter's conjunct the translator admitted exactly and S weakens (differential 237, 449–451, 453; the raw reading's
  boxed literal). The yardstick at the gate lost seven pushes to the third, each a correctness fix on the emulator
  (owner, 2026-10-22), its floors restated: `MAX(_ts)` where `s > '_'` and a sort where `t > 'é'` over `orders_ascii`,
  whose pattern admits U+0000; sorts where `t > '_'`, `t > 'true'`, `id > '1'` and `s > 'ab'` over `orders_declared`;
  `MIN(_ts)` where `id > '_'` over `orders_plain`. The reader's order test sends `u > 'a'` on Azure alone, for the same
  reason.
- **The emulator's U+0000 lowered the `Emulator` floors** — *recorded, a correctness fix.* The owner approved on
  2026-10-31, "Yes, fix PR first", that the `Emulator` floors come down by exactly the pushes shown unsound there, and
  on 2026-11-01, asked whether to cut the order fix to plain refusals under the emulator, "Cut it": the emulator being
  the adapter's own test target, a push lost to a refusal there is no over-refusal. The yardstick's floors are per
  target (`PushedFloors`); the Azure rows are unchanged. Read on 8085 (EN20261008), default / gate, base → new:
  sort 35 / 220 → 17 / 106; extreme 5 / 23 → 3 / 18; page 0 / 3 → 0 / 3; comparison 5 / 25 → 6 / 17;
  `orders_plain` sort 5 / 27 → 4 / 12, extreme 0 / 3 → 0 / 2; `orders_declared` sort 19 / 103 → 5 / 34, extreme
  3 / 8 → 2 / 6, comparison 3 / 21 → 1 / 6; `orders_ascii` sort 11 / 90 → 8 / 60, extreme 2 / 12 → 1 / 10. Every lost
  statement is one of three kinds, over `s`, `t`, `g` or `id`, which nothing keeps U+0000 out of (`orders_ascii`'s
  pattern admits it): a text sort, either way (D4, D5; default 19, gate 112); a sort over another key beneath an
  ordering against a parameter the cut refuses (D6, "Cut it": the `UNION ALL` over `orders_ascii` whose branch is
  `WHERE s > ?`, sorted by `w` read as `BIGINT`, in both runs, and `WHERE t > ? AND id IN ('_', '1') ORDER BY w` at
  the gate; default 1, gate 2); an extreme over such text (D4, D5; `MIN(g)` and `MIN(s)` in the default run, gate 6);
  an ordering against a parameter, refused outright by the cut (D6; `id > ?`, `id < ?`, `t > ?`, `s > ?`, default 5,
  gate 20). The default run's lost
  statements by trace line, the gate's likewise, are `reports/emu-nul/yardstick-c3-default-lost.txt` and
  `…-gate-lost.txt`, diffed against `821295f`'s default trace and `19d0565`'s gate trace on the same image. The anchor
  that kept a path holding no U+0000 against a parameter pushed was cut at the review ("Cut it"), every ordering
  against a parameter now refused under `Emulator`: read on 8085, the default run's comparisons went 6 → 0 and its
  sorts 17 → 15, `orders_declared`'s comparison 1 → 0, `orders_ascii`'s sorts 8 → 6; the gate's comparisons 17 → 0,
  its sorts 106 → 77, `orders_declared`'s sorts 34 → 26 and comparisons 6 → 0, `orders_ascii`'s sorts 60 → 39. Each
  lost statement holds an ordering of `id`, `e`, `s` or `t` against a parameter — `orders_ascii`'s `id > ?`, `e > ?`
  and `e < ?`, the `UNION ALL` over `orders_declared`'s `e < ?`, and the sorts beneath them, `e > ? ORDER BY e FETCH
  NEXT 3` among them — listed by trace line in `reports/emu-nul/yardstick-c5-default-lost.txt` and `…-gate-lost.txt`
  (against `a9efcac`'s traces; the lists hold the planted pass's too). The seek pushes 0 of 36 under `Emulator` and
  36 under Production. `EveryOrderTheReaderCompletesAgrees` holds its `CompletedByTheReader` rows over `ordering`'s
  `s`, `u` and `id` on Azure alone, eight of them D4/D5 ("Yes, fix PR first"): `ORDER BY id`; `s` sorted `NULLS
  FIRST`, `DESC NULLS LAST`, and, where not null, ascending, descending, under `FETCH NEXT 2` and as the key of `id`;
  and `MAX(id)`; the ninth, `u > 'a'`, was the 2026-10-22 entry's. So CI, whose one service is the emulator, no longer
  runs the reader's completion or the keyset seek through a service, only `CosmosOrderedCursorTests`' canned
  streams; a schema keeping U+0000 out of those paths would not give them back without the anchor the cut removed,
  so they wait for a job on Azure. Under Production every one of them pushes, and its plans are byte-equal.
  Not lowered: anything read under Production, and every floor not named here. The string rules and the wider plant
  (U+0000 at `orders_ascii`'s `s`, U+FDD0 beside it elsewhere) moved none: on 8085 the gate lost one `orders_ascii`
  sort beneath `t LIKE '_'` (D11), a statement not judged before, and read sort 106, extreme 18, comparison 17 and
  page 3, the floors. The partition run's gate floor is per target too (`PushedPartitions`): Azure's stays 206 / 993,
  and the emulator's is 206 / 987, read on 8083 (EN20260907) at the string rules and equal to the count of the
  emulator's plan digests, 990 at the order fix and 993 before it; then 983, and the default run's 204, at the review
  (below). The six lost, each sending no `WHERE` now and each
  shown wrong: the order fix's three, `(c."id" || '!') > '30'`, `(c."id" || '!') < '30'` and `c."id" < '6'` in a `CASE`
  beside `COALESCE(name, 'none') > '1'` (D7 by the model; digest lines 1562, 2923, 2475), which that commit refused
  without lowering this floor; and the string rules' three, `c."id" NOT LIKE '_prin_'` in two partitions and under a
  double negation with a category test (D11; digest lines 1281, 2163, 2164), `_` matching one unit of an escape there.
  The cut of the concatenation's path exemption ("Cut it") loses four more, read on 8085: `(c."id" || '!') LIKE 'B%'`
  and its negation, partitions 12 and 13, which the default run asks too, so it reads 204; and `(c."id" || '!') NOT IN
  ('30', 'TRUE')` and its negation, 686 and 687 (D13), with differential 485's `||`, `REVERSE`, `REPLACE` and `REPEAT`
  over `strings.s` in process. Under Production all ten push.
- **What the emulator's fix hands Stage 3** — *3B, recorded at §4; its parameter share taken.* S carries `Compare`'s
  emulator refusal, the stored spelling of compared positions and the string functions' emulator rules as data (3B's
  switch took a parameter's share: its compared value spelled stored by the printer, and no anchor under the emulator's
  set, the cut carried as a missing bound row), the plant joins 3B's gate,
  and `NulOrdering` is measured again first; §4's *What Stage 3 owes it* holds the list. 3R took none of it but the
  readers' guard on a member named with U+0000 or U+FDD0, which every reader built for a container keeps.
- **A U+FDD0 class in the theory** — *an `Emulator`-only gain, for 3B or later; not soundness.* Under the emulator's
  set a string function asks its operands to hold no U+0000 and no unit from U+E000, the high band U+FDD0 is read in
  (the rows and `CosmosFunctionSpellings.Refusals`), so a path whose pattern admits U+E000 or U+FFFD but not U+FDD0 loses a count, a
  reversal, a `POSITION`, a `REPLACE` or a `LIKE` it could keep. A class of its own in `chars`, reached as Z is, would
  give them back; Azure asks neither and gains nothing.
- **The probe account's next run checks Azure's order over the U+FDD0 witnesses** — *unrun.* The yardstick's plant
  now holds U+FDD0 alone, after a letter, before a `0` and after a U+0000 (`OrderPlanted`), and U+0000 at
  `orders_ascii`'s `s`, and its planted pass compares with them; Azure's order over them is measured nowhere yet, so
  the planted pass's Azure rows stand on `Service.StringOrderIsCodePoint` until that run is recorded. The order's
  pinning witnesses (`CosmosOutcomeWitnesses`, String/None) do not hold U+FDD0 or U+FDD0 `0` either, which spec §5
  promised: added, they fail `CosmosAxiomsTests.EveryAzureClaimHasARecordedRun` until that run reads the cell, and on
  8083 (2026-11-02) `ADocumentsStringsOrderByCodePoint` read no one answer over them, the harness placing them by a
  `>` it sends raw. Both for that run; the planted differential's D4–D7 rows hold the emulator's order meanwhile.
- **The emulator's sorts, extremes and orderings over U+0000 could be recovered** — *an optimisation, for the owner.*
  An ascending split by the exact holds-U+0000 test, `CONTAINS(p, U+FDD0 '0')`, with a per-feed-range reader, would
  push the rows free of it in order and the rest apart; a `<` weakened with that test would keep an ordering against a
  parameter pushed. The owner cut both on 2026-11-01 ("Cut it"): the emulator is the adapter's own test target, and
  Azure is unaffected. Not soundness.
- **An in-process sort over text holding U+0000 can raise** — *calcite-dotnet's.* With the emulator's sort over
  `t` refused, the gate's `ORDER BY c."$.category", t NULLS FIRST OFFSET 1` over `orders_ascii` is sorted by the CLR
  runtime, which raises "Failed to compare two elements in the array" over the plant's U+0000 (culture comparison,
  the merge item's `JavaComparisons.Compare`); Calcite raises the same over the statement, so it is not judged.
- **O7's losses at the switch** — *small each, Stage 3 unless named; four given back at h15.* The translator's
  weakenings S did not reproduce, each RU, never rows, the residual rechecked above. Since the switch (h15) S gives
  back, asking every template it holds and reading what the loader's one reading reads: the text-equality alternatives,
  an integer's string or number beside the presence (loss 1, `TextAlternatives` at h09; text only a double renders as
  is presence still); a compound compared with `TRUE`, with `FALSE` or unequal to `FALSE`, read as the compound or its
  negation (loss 3); an element path, read as any path's (its type tests S's beneath, below); and a number
  compared through a numeric cast against a literal within 2^53, as the guarded pair (C4n and C2 at h09,
  `ANumberComparedThroughACastSendsTheGuardedPair`); and, since 3B, a parameter compared by an inequality over a path
  not declared a string, as the literal's string branch with the parameter for its literal
  (`CosmosParameterPlanningTests`). Still lost: a compound unequal to `TRUE`, which the loader reads no
  reading of (`CosmosPredicateLoader.Truth`), though it is the compound's negation as `= FALSE` is, as nothing; `LIKE`'s
  string branch where a number's text or a boolean's may match the pattern, as presence (loss 4, below); presence the
  translator read through a term the IR holds opaque — a cast to `DATE`, `UUID` or a wrapping type, a cast Calcite widens
  around another to compare a literal past the target's range, a nested accessor, a typed reading compared with a
  fraction — as nothing (loss 5); arithmetic, as presence; a number compared through a cast against a literal past 2^53
  or through `RETURNING DECIMAL`, as presence, S proving no pair implied beneath (*S declines at the filter beneath
  some guarded pairs the gate holds implied*). Each the gate plans is held in the listing by its statement, and the
  cast of a cast by `CosmosPlannerTests`.
- **The declared-fact rewrite lowers before S** — *medium, Stage 3.* `CosmosFactRewriter` turns a UUID or instant
  comparison into a string one from the declared stored form before any statement is built, so S proves forms for the
  lowered conjunct and the lowering itself is C#'s. Line 33 checks it against S meanwhile (`RenderingRewriteTests`).
  Stage 3 makes the lowering templates over the declaration's stored-form facts and deletes the rewrite before the split.
- **A weakening's test of an element is declined beneath** — *done after 3A.* Every accessor the loader reads of an
  index, the text, each `RETURNING`, `JSON_QUERY` and the raw accessor, and each type test's body over each, are
  measured in process to answer as over a path holding the element, and as over an absent path where there is none
  (`CalciteItemMeasurementTests.AReadingOfAnIndexIsAsOfAPath`, no service run). `Calcite.ReadingsOfAnIndexAreAsOfAPath`
  names the readings an index reads as of a path (the text, every `RETURNING`, `JSON_QUERY` and the raw value), the
  vocabulary reads every accessor of an element through it, and the facts graph's rules of characters read the
  characters of its text and raw value through those readings. Every one of h15b's 40 and 42 looser lines sends h15's
  documents again or fewer, the three it traded an element's weakening for a declared field's test send both, and none
  is looser against 13fd800 (DESIGN.md, *An element's raw value is a path's*).
- **Lines 6 and 13b read the listing until g17** — *done at g17.* Line 6 is floors per input, each the conjuncts the
  input sent exactly at the switch under each asserted set (`RenderingSentTests.EachInputSendsAtLeastItsFloor`); line
  13b retired with the shadow. The mutation and gate-fault plants plan with S writing, their losses read against the
  unplanted run's.
- **Line 12 reads a sent `WHERE` under `Portable`** — *small.* The check run claims each `WHERE` as sent under the asserted
  set, `Portable`, and the emulator's beside it, while production plans under each container's own, `Production` on
  Azure; so a `WHERE` S proved under `Production` alone — an ordering over a string that may hold U+0000, as
  differential 2's `(c.label > @p0) OR IS_BOOL(c.label)` — reads Unproven there, and line 12's kill on "an Unproven
  `WHERE` S's composite proved" cannot be told apart from it; at the gate those forms took the coverage line past 5 % (82
  of 1,358). Every conjunct the check reads is S's now, so the coverage line — retired as a kill line by spec §7 — reports
  S's figures, and line 12's other parts hold: no refutation, every bundle complete. Checking each `WHERE` under the set
  it was planned under too would let the kill be asserted, and S's forms be held to the line again; since 3B a `WHERE`
  holding an anchored comparison with a parameter is, an anchor place being written under `Production` alone.
- **Source B's long run judges some forms on no measured document** — *small.* At 5,000 trials with S writing
  (`NoGeneratedFormHasAWitnessOverALongRun`, line 1b), 0 witnesses over 110,580 proofs, and 213 forms beneath a stratum
  no cell meets; but 621 forms S would send are judged on no measured document. The 40 it prints are each over a reading
  the evaluator tosses a coin on — a cast of a raw value or of text to a number, a typed `DECIMAL` — and none is beneath a
  stratum. The pull request's 30 trials meet none (line 2). Modelling those readings in `IrEval`, beside the raw orderings above, would
  measure them.
- **Source A's evaluator throws on some bundles the loader builds** — *small.* `IrEval` compares no cast of a raw value
  to `BOOLEAN` with a boolean over a stored number, though `CAST(c."$.category" AS BOOLEAN) = TRUE` loads to that
  comparison; no raw value, nor its cast, on the left of another reading or a function's value, since it takes the
  right side as a literal; and no type or presence test over a function's value. Each throws an exception other than
  `NotSupportedException`, so source A (`RenderingSoundnessTests.Generated`) would fail on such a bundle rather than
  count it unmeasured. The pull request's run meets none, and judging those statements' forms in process found nothing.
  Two more throw the same way: a `LIKE` whose pattern ends in U+0000, through Calcite's own `LikeFunction`, where
  Calcite fails the statement over every row not null (`Calcite.LikeEscapesByNul`); and a raw value compared with
  another, which two `CHAR` fields of one length build as two `VARCHAR` fields do (`InvalidCastException`). No atom the
  audits of a reading ask reaches either. Modelling these in `IrEval`, a raise for the pattern and a coin for the pair,
  or raising `NotSupportedException` where it models none, would let the soundness line read them or say that it did
  not.
- **The service-backed fixtures name their service** — *small.* A fixture that plans against the account the tests run on
  (the differential, the connection, lookup and self-join tests) names the emulator (`serviceTarget`) wherever the
  endpoint is this machine's, so the emulator legs plan under the emulator's set and the probe account's run under
  Azure's; the planner's tests, which run no statement, plan under each container's own set, Azure's, on every leg.
- **The rendering check costs more than decision D11 accepted** — *small, for the owner.* D11 accepted about +13–17 s
  a pull request on a leg with no emulator and +10–20 s on the emulator leg. Measured at PR D's review (2026-10-22,
  net10.0 Release, the machine 56–83 % busy): `Facts.Rendering` took 83.5 s against 58.1 s at `main`, +25.4 s a leg (98.0 s
  on net8.0); its shared check run 58.7 s against 46.4 s, first in a process; and on the emulator leg the service-gated
  classes beside it about 23 s more (witnesses 15.6 s, `CosmosEval` 1.4 s, recall about 3 s, gains 0.4 s, fixtures about
  2.4 s). Planning is most of the run: its bundles took 5.3–5.6 s of 36 s warm. The owner accepts the measured figures,
  or D11's fallback runs the partition run at 100 predicates a pull request, about 3 s off, which moves the coverage and
  precision lines off the 200 they are measured on.

---

## 11. Unsettled questions

These are not features. They are things believed but not measured, and each one is a defect waiting
for the right query.

- **Two-argument `TRIM` and `TRUNCATE`.** Left out for want of a measurement.

---

## 12. Read off Flink's connector SPI

Flink is the most complete Calcite-based connector framework in the open, and its source and sink
*ability* interfaces are a catalogue of what a pushdown-capable connector can offer. Each row below is
an interface a Flink connector implements and what it would mean for Cosmos; abilities already
covered here are not listed. Every Cosmos operation named was compile-checked against the SDK this
project references.

### Source abilities

| Flink | Here |
|---|---|
| `SupportsPartitionPushDown` | **worth taking.** Hands the planner the list of partitions. `GetFeedRangesAsync` gives the physical ones. |
| `SupportsDynamicFiltering`, `SupportsLookupCustomShuffle` | **closed by measurement** — the service's query router already prunes an `IN` over the partition key to the partitions owning the values, cross-partition execution already fans out per feed range, and per-key routing costs the per-query floor times the key count. See *The lookup restriction is already routed* in `DESIGN.md`; `CosmosLookupRoutingMeasurementTests` reruns the evidence against any real account. |
| `SupportsReadingMetadata` | **small.** Metadata columns declared rather than always promoted: `_rid`, `_self`, `_attachments`, and the per-item `ttl`. Would also let `_ts`/`_etag` stop occupying ordinary column ordinals. |
| `SupportsRowLevelModificationScan` | **worth taking.** The scan is told it is feeding an `UPDATE`/`DELETE`, so it can read only what the modification needs. Both are implemented and read whole documents to use two paths out of them — `id` and the partition key — which for a row model carrying whole documents is the whole cost of the statement. |
| `SupportsWatermarkPushDown`, `SupportsSourceWatermark` | **only with the change feed.** Streaming concepts; the change feed is the analogue, and `_ts` the natural watermark. See *change feed*. |

### Lookup abilities

| Flink | Here |
|---|---|
| `FullCachingLookupProvider` | **worth considering** for small containers: load the whole thing once and never call the service on a miss, with a reload strategy. A lookup table of a few thousand documents is exactly this. The partial cache — per execution and, by declared policy, across them — is done; see `DESIGN.md` under *The lookup join's caches*. |
| Lookup retry (FLIP-234) | **probably not.** Flink retries a lookup that comes back empty, for late-arriving reference data. The SDK already retries throttling, which is the failure that actually happens here. |

What the lookup join still declines, after #193 took left joins and `UUID` keys:

- **A `UUID` key whose form is guarded** — *small.* The form is asked of the container's unconditional
  facts. One stated under a discriminator holds of the documents the probe side's own filter admits, and
  that filter is in the same statement as the restriction, so the probe's conjuncts could prove the guard
  the way `CosmosFactRewriter` proves one for a sibling conjunct.
- **Other converted keys** — *small each.* A `CAST(… AS INTEGER)` over a path declared integer, or an
  instant over a declared ISO shape, is restricted the same way: spell the key in the stored form. Only
  the `UUID` was asked for.
- **A key only the probe's own filter makes restrictable** — *small, request units.* The rendering graph is asked of
  the restriction over the container's declaration (`CosmosLookupJoinRule.TryProbeKey`), where the rule asked what the
  probe's filters establish (L1, `OracleLicence.Key`), so a text key over a path only a kind the probe's `WHERE` keeps
  declares a string is joined by reading the container side, as Calcite's own join does
  (`CosmosLookupJoinRuleTests.ATextKeyOverAPathOnlyTheProbesKindDeclaresAStringIsNotALookup`). The claim could be
  stated beneath the probe's filter, as an admission's later round is beneath what the rounds before admitted, the
  restriction being written beside that filter.
- **A text key over a path not declared a string** — *small, and a measurement first.* Such a key is a
  rendering, and the raw `path IN (@k…)` loses a stored number or boolean that renders as a key, so it
  is declined (see `DESIGN.md` under *What the lookup join reaches*). Guarding the restriction —
  `OR IS_NUMBER(path) OR IS_BOOL(path)`, rechecked by the join's key comparison — is sound and fetches
  every non-string document per batch; spelling each key as the string and, where it reads as one, the
  number and the boolean it renders from is tighter and needs Calcite's rendering of every number
  pinned. Either wants the cost of a mixed-type container measured against reading it once.

### Sink abilities

| Flink | Here |
|---|---|
| `SupportsTargetColumnWriting`, `SupportsRowLevelUpdate` | **Patch** — the `UPDATE` tier, waiting on a column a `SET` could target; see sections 3 and 6. |
| `SupportsDeletePushDown` | **Done**, and run on the emulator alone — the whole-partition delete plans and is gated on a probed account capability; see section 3. |
| `SupportsTruncate` | `TRUNCATE TABLE` — per-partition deletes, or recreating the container, which is cheaper and has different semantics. Worth deciding deliberately rather than by default. |
| `SupportsOverwrite` | Upsert, which is native (`UpsertItemStreamAsync`). |
| `SupportsPartitioning` | Writes routed by partition key. Bulk mode already groups by partition, so this is mostly about telling the planner. |
| `SupportsWritingMetadata` | Writing the per-item `ttl`, which is a real Cosmos feature with no column to put it in today. |
| `SupportsStaging`, `SupportsBucketing` | **Not applicable** — two-phase commit for `CTAS` and bucketed layouts have no Cosmos counterpart; recorded so nobody looks again. |
