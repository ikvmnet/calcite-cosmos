# 22. Troubleshooting

Each entry is a symptom, its usual cause, and the fix. Most problems are of one of two kinds: a
connection that fails to open because of the model, or a query that works but reads far more than it
should because part of it did not push down. For the second kind, start with `EXPLAIN PLAN FOR`
(Chapter 20).

## Opening a connection

**`ClassNotFoundException` naming `CosmosSchemaFactory`, or "error instantiating schema".**
The factory is not named assembly-qualified, or the adapter assembly is not loaded yet. Use
`"Apache.Calcite.Cosmos.Adapter.CosmosSchemaFactory, Apache.Calcite.Cosmos.Adapter"` and touch the
assembly at start-up with `_ = new CosmosSchemaFactory();` (Chapter 2). The real message is usually one
or two inner exceptions down — print the whole chain.

**"Operand 'endpoint' is required unless 'clientFactory' is given."**
Neither was supplied. Chapter 5.

**401/403, or "does not have required RBAC permissions", with Entra ID.**
The identity has a control-plane role but no data-plane role assignment, or a custom role without
metadata reads. Assign Cosmos DB Built-in Data Reader (or Contributor) on the account. Chapter 5.

**"Operands 'lookupCacheMaxRows' and 'lookupCacheExpireSeconds' come together."**
Give both or neither. Chapter 12.

**"Operand 'constraints' on container '…': …"**
A constraint did not parse or compile, or is a kind not read yet (`CHECK`). The message names the
container. Chapter 16.

**"Operand 'schema' on container '…' must be a JSON Schema object."**
`schema` must be an inline object, not a string or a path. Chapter 14.

**Every container disappeared except the one I described.**
Listing any container turns discovery off. List every container you want. Chapter 4.

## Queries that are slow or expensive

**Sorted, paged queries read the whole container.**
Almost always null placement. Set `DefaultNullCollation = "LOW"` on the connection, or write
`NULLS FIRST` (ascending) / `DESC NULLS LAST`. Also check the key is a path and not a cast or the
promoted partition key column; that a `JSON_VALUE` key is over a path the schema declares the type it
reads — a string without `RETURNING`, the `RETURNING` type with it — since anything else sorts in
process; and that a multi-key sort has a matching composite index. Chapter 9's checklist.

**A sort on the partition key column runs in process.**
That column is `VARIANT` and cannot be sorted. Sort on `JSON_VALUE(c."DOC", '$.<path>')`, and declare
the path a string in the container's schema for that sort to reach the service. Chapters 7 and 9.

**A filter on a `JSON_VALUE` column sends only `IS_DEFINED(…)`, or a longer form, and a recheck.**
That is what the adapter can prove of a text comparison, a `LIKE` or a cast to a number (Chapter 8). If
the property is always a string, declare `"type": "string"` for it (Chapter 14) and the comparison is sent
as written; if it is always a number, read it with `RETURNING` rather than a cast.

**A query the schema rules out still makes a request.**
A request is left out only where the `WHERE` it would send keeps no document the schema admits and
nothing in it can fail on one, which the adapter can show; `EXPLAIN` then marks its converter
`sends=[nothing]`. A cast to `INTEGER` over numbers an `INTEGER` may not hold, a `RETURNING` of a type
the declaration does not name, a comparison of two properties, a function's result, or a weaker form
the adapter sends beside a part the service cannot take exactly keeps the request where the service
can take the whole `WHERE`, or fails where every document would (*A query the schema rules out
fails*, below). Over a property declared `"integer"`, `RETURNING DOUBLE`, and `RETURNING BIGINT` over
integers within an `INTEGER`'s range, are sent even where the property is required (Chapter 23). A
comparison through a cast to `DOUBLE` may keep the request too (Chapter 23). Where the part the schema
rules out stays in process, one request goes out, reading the documents Calcite reads. A pushed `COUNT` or
`SUM` with no `GROUP BY` is sent, its `WHERE` written `false` where one filter alone keeps nothing,
since it answers one row over no document; the sum goes beside a count and reads `NULL` where the count
is 0, as in Calcite. Where a part
that can fail on a row stays in process beside a part sent that keeps nothing, there is no request and
no row for it to fail on; a type test of anything but a path still fails, before any row (Chapter
14.2's last case). Chapters 14.2 and 7.

**A filter that pushed before reads the whole container.**
Watch `cosmos.rendering.declines` (Chapter 20). Its `unavailable` reason on a schema's first plans means
the plan arrived before the schema's reasoning was built and waited five seconds for it — reuse schemas
rather than building one per request, and do not build many at once: schemas made together share the
processor, and on a busy machine eight took up to ten seconds (Chapters 6 and 19); `incomplete` means the
filter's question is too large, which fewer conditions or a shorter `IN` list avoids. A decline keeps the
rows right and costs request units. On the emulator, a text ordering over a string that may hold U+0000
sends only the property's presence and is rechecked, by design (Appendix E.2).

**`UPPER`, `LOWER`, `CHAR_LENGTH`, `SUBSTRING`, `TRIM`, `REPLACE` or `LIKE '%a%'` over a declared string runs in process.**
Calcite's string functions are Java's and the service's are its own, and they part over some characters:
a case mapping outside ASCII (`ß` is `SS` to Calcite), a count over a character beyond U+FFFF (an emoji is
two to Calcite), a trim over white space other than a space (a tab, U+00A0), and a search past a U+0000
(Azure's `REPLACE` and `CONTAINS`, which answers a `LIKE '%a%'`, stop at the first). Each pushes only
where the container proves the string holds none of those — a `pattern` such as `^[ -~]*$`, an `enum`, a
stored form, or the statement's own `IN (…)`. In a projection the property alone is still read at the
service, and only the function runs in process; in a filter the comparison runs in process, over the
documents the rest of the filter keeps, which are read whole. `REPLACE` and `REPEAT` ask something of
their other operands as well, a search that is not empty and a count the service repeats as far as
Calcite does; on both targets `REPLACE`'s search holds no U+0000, which the service answers otherwise
than Calcite over and Azure fails some statements over, its replacement may be any string on Azure, and a
`SUBSTRING`'s length is at least 0. Chapter 14.4 and Appendix B.2 say which pattern lets which function
push.

**A comparison with a UUID, a timestamp or a number stored as text reads the whole container.**
The container does not declare the stored form, or the query reads it with a spelling that cannot push.
Declare a `pattern` (Chapter 14). A comparison of an instant stored as ISO-8601 text is computed in
process however it is read, `PARSE_DATETIME` and `CAST … FORMAT` included; compare the text itself
where the strings are written in one shape, and read a calendar date with a plain `CAST … AS DATE`,
which pushes against a literal (Chapter 15). A pattern that one reading of ECMA-262 rejects is no form:
a UUID pattern with bare braces, `^{…}$`, or with `\-` for a hyphen outside a class, is a literal without
the `u` flag and an error with it, and earlier versions read both as forms. Write `\{…\}`, and `-` or
`[\-]` (Chapter 14.3). A pattern with a space in it is no form either, unless the stored strings hold that
space.

**A query with a parameterised partition key fans out to every partition.**
Routing is decided from literals while planning; a parameter does not route. If the partition key is
fixed per tenant or per request, consider writing it as a literal (it is still sent as a bound
parameter) — at the cost of a plan per value. Chapter 8.

**`SUM`/`AVG`/`MIN`/`MAX` over a property read every document.**
Value aggregates push only over non-nullable inputs, and a document property is nullable. Chapter 10.

**A join reads both containers whole.**
The lookup join did not apply: check it is an inner or left join on one equality with the container on
the right, the keys are of a bindable type (not the `VARIANT` partition key column; a `UUID` only where
the container's schema gives the path a UUID format), the schema declares what the fetch needs (a text
key's path a string; for a key over a number, a `DOUBLE`, `FLOAT` or `BIGINT` key's path kept within
2^53 of zero, by bounds or an `enum` or `const`, a `TINYINT` key's an integer, an `enum` or `const`, or a
number bounded below so that none is read as a whole number under 0, by a `minimum` of 0 or more or an
`exclusiveMinimum` above -1, and never a `REAL` key), and there is no limit or
grouping on the container side.
Chapter 12.

**Plans on the emulator are worse than on Azure.**
Before EN20261123 the emulator reports zero documents for every container, so plans are made without row
counts. Test plan choices against a real account. Appendix E.

**Many short-lived connections are slow to open.**
Each new data source reads every container's definition, creates a client, and plans its first
statements from nothing (Chapter 19). Keep connection strings identical so pooling shares one, or own the
data source. Chapter 6.

## Queries that fail

**A query the schema rules out fails.**
Calcite fails on every document the schema admits — `RETURNING INTEGER` or `RETURNING DOUBLE` over a
required string, a cast to `BOOLEAN` over a required integer — so the filter stays in Calcite and fails
as it does there, rather than be answered with no rows. What the query asks of the property is not
what the schema says it holds; ask it as the schema does. Chapters 14.2 and 7. Over a property declared
`"integer"`, `RETURNING DOUBLE`, and `RETURNING BIGINT` over integers within an `INTEGER`'s range, do
not fail: they are sent and answer what the service finds, where Calcite fails (Chapter 23).

**`CosmosMaterializationException: Expected a JSON string, got Number` (or similar).**
A document holds something the query's type cannot hold — `RETURNING INTEGER` over a property that is
sometimes `30.7`, `VARCHAR ARRAY` over an array of numbers. Fix the declaration or the data; the
adapter refuses rather than coerces. (A property that is sometimes a string or an object under
`RETURNING INTEGER` reads null instead.) Chapter 7.

**`CosmosMaterializationException: A value read as a UUID is not one`.**
A document contradicts a declared UUID form. The schema is wrong for this container, or a writer wrote
something else. Chapter 14.

**`CosmosMaterializationException: A JSON number of '9.223372036854776E+18' is outside the range of BIGINT`.**
A document holds an integer written outside the 64-bit range — 2^63 or more, or less than -2^63. Azure
stores such a number as a double, and a double that size is no `BIGINT`: Calcite refuses it too, and the
adapter will not round it to the nearest `BIGINT` instead. Read the property with `RETURNING DOUBLE`, or as
text with no `RETURNING`. On the emulator the same document reads `9223372036854775800` rather than
failing: the emulator prints such a number that way, and it is a valid `BIGINT` (Appendix E). Chapter 7.

**`CosmosMaterializationException: Column 'DOC' of document "…" holds text that is not UTF-8 at $.…: the
bytes ED A0 80 in "…"`.**
Some client wrote that document with bytes that are not UTF-8 — a lone surrogate encoded on its own, a
CESU-8 pair, a stray byte. Azure stores such bytes exactly as they were written; the emulator refuses them.
Calcite has no string that compares the way the service compares those bytes, so the adapter refuses the
value rather than guess at one. The message says which column or path holds it, which document (where the
row identifies it), where in the value the bytes are, and the bytes themselves.
- **Rewrite the document with valid UTF-8.** A writer that escapes the character instead (`\ud800` in the
  JSON) has it stored as U+FFFD, which reads.
- **Or leave the value out of what the statement reads.** Only a statement whose rows carry the bytes into
  a reading fails: one that selects other columns, or filters the document away at the service, answers,
  even in the same logical partition.
- **But `SELECT *`, and any statement not pushed to the service in full, read the `DOC` column of every
  document they scan**, so one such document fails all of those over its container, and fails them part
  way through, after earlier rows have been returned. Chapter 7.

**"… is evaluated by the service and has no in-process body."**
A Cosmos-only function (full text, scoring, `REGEXMATCH`, the string conversions) could not be pushed
— most often because its first argument is not a property path. Rewrite it so it can be. Chapter 17.
A type test (`IS_DEFINED`, `IS_STRING`, …) has a body only over `JSON_VALUE` or `JSON_QUERY` of a path:
over a promoted column, an item taken with `[…]`, a cast or a function's result Calcite fails it on every
row, and so does the adapter. Test the path instead (Appendix B.5).

**"Cosmos never returns a relevance score" / `ORDER BY FULLTEXTSCORE(…)` fails through a connection.**
`ORDER BY RANK` cannot be recovered through a `CalciteConnection` ([#46](https://github.com/ikvmnet/calcite-cosmos/issues/46)).
Use a planner you build (Chapter 21), or filter with `FULLTEXTCONTAINS…` instead of ranking. Whichever
route, an ordering on a score has to say `DESC`: Cosmos ranks only best first, and an ascending one —
the default when no direction is written — is never pushed (Chapter 17.3). The message says both, since
it cannot see which ordering it is under.

**"cannot translate call FULLTEXTSCORE" in a planner you build.**
The ordering on the score is ascending, or has no direction: add `DESC` (Chapter 17.3).

**"The index path corresponding to the specified order-by item is excluded" (400).**
Should not happen through the adapter, which reads the container's indexing policy and sorts an
excluded path, `_etag` and an unindexed computed property in process (Chapter 9.2). If it does, the
policy changed after the schema was built: rebuild it.

**`SC2005 'FullTextScore' is not a recognized built-in function` (or the full text functions fail).**
You are on the emulator, which does not implement full text search. Use a real account.

**"ORDER BY item expression could not be mapped to a document path" (400, 2206).**
Should not happen through the adapter — it never sends an expression sort other than a geodesic
distance. If you see it, report the query.

**"Parameter ?0 holds a lone surrogate, which the Cosmos DB SDK cannot encode as UTF-8, so the statement
cannot be sent" (`CosmosExecutionException`) when a statement runs.** A parameter was bound to a string
holding a lone surrogate — half of a character beyond U+FFFF, such as one cut from an emoji by a substring in
the application — and the statement sends it for the service to read: a comparison, say. The Cosmos SDK
encodes a statement as UTF-8 and cannot encode one, so nothing is sent; the adapter refuses the value by name
before the SDK's encoder throws `EncoderFallbackException`. A literal holding one, `U&'\D83D'`, is computed in
process instead, and so is a column computed from parameters alone, `UPPER(CAST(? AS VARCHAR))`, which is
never sent; a parameter the service reads is not known until it is bound. A text ordering checked when the
statement runs (Chapter 8.7) is sent without the value, and answers; so does any other text comparison with it
that `AND` and `OR` alone lead to from a conjunct of the `WHERE` but one in a condition Chapter 23 names, the
keyset seek's equality among them, its conjunct sent as `true` and rechecked in process, and a weaker form
sent for a comparison kept in process, sent as `true` too. Beneath a `NOT`, in a `CASE`, beneath a truth
test but `IS TRUE` or in `IS DISTINCT FROM`, beneath an aggregate such as `COUNT(*)`, a grouping, a
`DISTINCT` or a ranking, in a join's looked-up side, or in a condition Chapter 23 names, which is written
whole as before, the statement may still fail. A parameter of a sized type, `VARCHAR(2)` say, holds the value
cut to that length, which may leave half of a character beyond U+FFFF where a whole one was bound. Bind a
value that fits whole, or compare in the application. Chapter 8.

**"Parameter ?0 cannot be converted to its type, BIGINT, as Calcite converts it when a row reads it"
(`CosmosExecutionException`) when a statement runs.**
A parameter was bound to a value Calcite cannot read as the type it gave the parameter, which is the
type of what the parameter is compared with: a string that spells no number where a number is compared,
a NaN or an infinity bound to a numeric parameter, a string bound to a `BOOLEAN` or a `UUID`, a date
bound through Calcite's own driver where a timestamp is compared. The message names the exception
Calcite's conversion raised. Calcite's own plan fails the same way once it reads a row, so the adapter
fails before anything is sent. Bind a value of the parameter's type. Chapter 8.7.

**"Parameter ?0 cannot be read as the FETCH count, as Calcite's limit reads it" (`CosmosExecutionException`)
when a statement runs.**
A row count was bound to a value Calcite's limit does not take: a string through Calcite's own driver, a
NaN, a negative number or a null. Calcite's own plan fails the same way, so the adapter fails before
anything is sent. Bind a number of rows. Chapter 9.

**"Parameter ?0 holds Infinity, which the Cosmos DB SDK writes as a JSON string rather than a number"
(`CosmosExecutionException`) when a statement runs.**
A parameter was bound to a number past its type's range, the string `'1e400'` for a `DOUBLE` or the double
`1e39` for a `REAL`, which Calcite's conversion makes an infinity, or to a NaN or an infinity where its type is
`ANY` or `VARIANT`, which Calcite does not convert. No JSON number holds one, and the service would read the
string the SDK writes as a string, so the statement fails rather than answer otherwise, even where Calcite
answers. Bind a finite value within the type's range. Chapter 8.7.

**400 on a query with `SQRT`, `ASIN` or `ACOS`.**
Cosmos fails the whole statement for an out-of-domain argument. Guard the input with a `CASE`. Chapter 8.

**`409 Conflict` from an `INSERT`.**
A document with that `id` already exists in that partition. Chapter 13.

**An `UPDATE` is refused while planning.**
It sets a column other than `DOC`. Only `SET "DOC" = …` is supported. Chapter 13.

**A `DELETE` of a whole partition answers 400 "Partition key delete feature is disabled".**
Should not reach you — the adapter probes for the capability first and falls back. If it does, report
it. Chapter 13.

**`ClassNotFoundException: org.apache.calcite.jdbc.CalciteJdbc41Factory`.**
Your code called `Frameworks.getPlanner` or `RelBuilder.create`. Publish Calcite's assembly to IKVM's
boot class path first. Chapter 21.

**"Unable to implement" / "could not be implemented" for a plan with a join, in your own planner.**
The calc pass after the planner is missing. Chapter 21.

## Results that look wrong

**A query returns fewer rows than expected, with no error.**
Suspect a declaration first. A JSON Schema that does not describe every document (Chapter 14) or a
`UNIQUE` constraint that is not really unique (Chapter 16) loses rows silently. Remove the declaration
and compare.

**A `JSON_VALUE(…) = '30'` filter also matches documents storing the number 30.**
That is SQL's meaning — `JSON_VALUE` returns text, and the number renders as `'30'`. Use `RETURNING
INTEGER` to compare numbers, or `IS_STRING` to restrict to strings. Chapter 7.

**A timestamp parsed with `yyyy-MM-dd'T'HH:mm:ss` has the wrong month and no minutes.**
Calcite reads `mm` as a month. Use `%M` or `MI`. Chapter 15.

**`JSON_VALUE(… RETURNING VARCHAR ARRAY)` is always null, and `UNNEST` of it gives no rows.**
Use `JSON_QUERY(… RETURNING VARCHAR ARRAY)`. Chapter 11.

**Rows differ between the emulator and Azure.**
The emulator accepts some statements Azure rejects and rejects some Azure runs (Appendix E). The real
service is the reference. One that shows in rows: the emulator returns an integer written between 2^63
and 2^64 as written in a document read whole, and as a nearby integer when a statement selects it — 2^63 as
`9223372036854775800` — so a query that pushes the selection and one that reads the whole document answer
different numbers. Azure stores such an integer as a double and answers it one way.

**Sorting puts missing values first.**
That is Cosmos's order, and what `DefaultNullCollation = "LOW"` asks for. For nulls last, the sort runs
in process.

---

[← Previous: Embedding the adapter in your own planner](21-custom-planner.md) · [Contents](README.md) · [Next: Limitations and known issues →](23-limitations.md)
