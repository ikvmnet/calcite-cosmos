# 8. Filtering and projecting

A `WHERE` clause is where most of a query's cost is decided. A predicate the service evaluates
returns the matching documents; a predicate evaluated in process returns every document in the
container first. This chapter describes what reaches the service, what does not, and how to write
predicates and projections that do.

## 8.1 How a predicate reaches the service

The adapter takes a `WHERE` clause apart at its top-level `AND`s and treats each conjunct separately:

- A conjunct that renders exactly is **sent as written**.
- A conjunct that does not render, but *implies* something that does, has that implication sent, and
  the original conjunct is **rechecked in process** over the rows that come back.
- A conjunct that implies nothing renderable is evaluated **in process** only.

```sql
SELECT c."id" FROM "products" AS c
WHERE c."$.category" = 'bikes'
  AND JSON_VALUE(c."DOC", '$.name') SIMILAR TO 'T%'
```

```
→ Cosmos:     … WHERE (c.category = @p0)        -- one partition, bikes only
  In process: name SIMILAR TO 'T%', over the bikes that come back
```

This is always safe — the service returns a superset and the recheck restores the exact answer — and
it is often most of the benefit, because the conjunct that pushes is usually the selective one.

An `OR` is different: dropping a branch would lose the rows only that branch matches. A disjunction
is sent whole where every branch renders, and otherwise **weakened** — something every branch implies
is sent, and the disjunction is rechecked in process.

**What is sent is proved first.** A conjunct over document values — comparisons with literals, `IN`
lists, null tests, type tests, `LIKE`, functions, `CASE`, an array's element, and `AND`, `OR` and `NOT`
over them — is sent only in a form the adapter has proved keeps exactly the rows SQL keeps, on the
service the schema names (`serviceTarget`, Chapter 4): the cheapest such form, with its guards. Where it
proves none, the conjunct is kept in process and only what it proves the conjunct implies is sent as its
weakening, itself a filter proved as any other: a comparison the weakening guards with a type test, say
`IS_NUMBER(c.price) AND c.price > 50`, is sent where its guard proves the comparison exact. A conjunct
holding a parameter is proved the same way, its comparison reasoned as one with a literal (8.7), but for
the conditions Chapter 23 names, which are still written whole as the adapter writes them.

**A conjunct the proof declines reads the container.** On a schema's first plan the proof waits for
its reasoning to be built, at most five seconds; a statement whose question is too large to finish is
declined too. A conjunct declined so stays in process with nothing sent for it: the answer is still
right, but the container is read for it, and the decline is counted on `cosmos.rendering.declines`
(Chapter 20). Where conjuncts proved one at a time are not proved together, none is sent exactly, but
each is sent as the weakening proved for it and rechecked.

## 8.2 What renders

| SQL | Cosmos SQL |
| --- | --- |
| `=`, `<>`, `<`, `<=`, `>`, `>=` | the same operators (`<>` as `!=`) — subject to 8.3 |
| `AND`, `OR`, `NOT` | the same, with guards that keep SQL's three-valued logic (8.4) |
| `+`, `-`, `*`, `%`, unary `-` | the same; compared in a filter, in process (8.8), but in a condition the adapter's older writer keeps whole (Chapter 23) |
| `/` | the same, where Calcite computes the quotient as a `DOUBLE`; an integer or `DECIMAL` division runs in process |
| `x IS NULL` | `(NOT IS_DEFINED(x) OR IS_NULL(x))`, and over an accessor whatever else it reads as null (8.4) |
| `x IS NOT NULL` | `(IS_DEFINED(x) AND NOT IS_NULL(x))`, likewise |
| `x IN (a, b, c)`, `x BETWEEN a AND b` | equivalent comparisons — measured to cost exactly what the native forms cost |
| `x LIKE 'abc%'`, `'%abc'`, `'%abc%'`, `'abc'` | `STARTSWITH(x, 'abc')`, `ENDSWITH`, `CONTAINS` (over `x` proved to hold no U+0000), `x = 'abc'` |
| `x LIKE` any other pattern | Cosmos `LIKE` |
| `UPPER(x) LIKE '%ABC%'` (ASCII, over `x` proved ASCII and to hold no U+0000) | `CONTAINS(UPPER(x), 'ABC')` — the fold computed at the service |
| `CASE WHEN … THEN … ELSE … END` | nested `(cond ? a : b)` |
| `COALESCE`, `NULLIF`, `NVL`, `IFNULL` | the `CASE` Calcite expands them to |
| `SUBSTRING`, `POSITION`, `TRIM` (spaces), string, math and array functions | Cosmos functions — [Appendix B](appendix-b-functions.md) |
| `IS_DEFINED(x)`, `IS_STRING(x)`, … | the same Cosmos functions, over `JSON_VALUE` or `JSON_QUERY` of a path; over anything else the statement fails, as in Calcite (Appendix B.5) |

`LIKE` has four refusals. A pattern containing `[` or `]` is never sent as Cosmos `LIKE` — Cosmos reads
a bracket as a character range, SQL reads it literally — so it is sent only where an equality or a
`STARTSWITH`, `ENDSWITH` or `CONTAINS` says it, a bracket in their text being itself to both:
`LIKE 'a[1]%'` is `STARTSWITH(x, 'a[1]')`, and `LIKE 'a[1]_'` runs in process. `LIKE … ESCAPE` is
declined, and so is a pattern holding
U+0000, which Calcite reads as an escape where none is written — before `_`, `%` or another U+0000 it
matches that character itself, and before anything else it fails the statement — where Cosmos reads
U+0000 as a character. And a pattern that is not a literal is declined, because only a literal can be
checked for brackets.

A `LIKE` over `UPPER(x)` or `LOWER(x)` is sent as the same narrowest test over the fold —
`UPPER(x) LIKE '%ABC%'` is `CONTAINS(UPPER(x), 'ABC')`, `LIKE 'ABC%'` under it `STARTSWITH(UPPER(x),
'ABC')` — where the fold is proved to be Calcite's: what is known of `x` — a `pattern` such as
`^[ -~]*$`, an `enum`, a sibling `x IN (…)` — says it holds ASCII alone (Chapter 14.4), and, for one run
between two `%`, no U+0000, at which Azure's `CONTAINS` stops reading. A run of `%` reads as one, so
`'%%ABC%'` is `'%ABC%'`. This is the shape an ORM writes for a case-insensitive "contains". The service's
case-insensitive form of the test, `CONTAINS(x, 'ABC', true)`, asks the same without computing the fold
and is not sent in a filter yet. Where the reasoning that decides it declines (Chapter 20.2), the fold
and the pattern run in process.

A plain `LIKE` is sent as the narrowest test that says its pattern: an equality for literal text alone,
`STARTSWITH` for a prefix, `ENDSWITH` for a suffix, `CONTAINS` for one run of text between two `%`, and
Cosmos `LIKE` for any other. One run between two `%` stops at the same U+0000 whichever is sent:
`'%b%'` does not find the `b` of `a`U+0000`b`, so that shape pushes where `x` is proved to hold none.
`_` is one code point to both engines, but the service's matches a line terminator and Calcite's never
does, so a pattern holding `_` — `'a_b'` — pushes only where `x` is proved to hold no line terminator,
and runs in process elsewhere. In a select list it is not yet held to that: it is sent, and a string
holding a line terminator can read true where Calcite reads false (Chapter 23). Every other shape —
`'a%'`, `'%a'`, `'%a%b%'` — pushes wherever `LIKE` does.

The value matters as much as the pattern. Calcite's `UPPER` is Java's, which writes `ß` as `SS`; the
service's `UPPER` and its case-insensitive match leave `ß` as it is, so `UPPER(x) LIKE '%SS%'` keeps
`aßb` in Calcite and the service loses it, and no check of the rows that come back can bring back a row
that never arrives. Where nothing proves `x` ASCII, the fold and the pattern run in process, over the strings the
service sends.

## 8.3 Comparisons over document values

Comparing a document property is where SQL and Cosmos most often disagree, because SQL compares typed
values and a JSON property can hold anything. How the adapter handles a comparison depends on how the
property is read.

### System properties: exact

`id`, `_ts` and `_etag` are typed and present on every document, so a comparison of one with a literal
is always exact:

```sql
WHERE c."id" > 'bike-1' AND c."_ts" > 1700000000
→ WHERE ((c.id > @p0) AND (c._ts > @p1))
```

An ordering of `id` against another path turns on the characters `id` holds as well: Azure allows every
character in an `id` but `/` and `\`, and the service orders strings by code point where SQL orders them
by UTF-16 code unit (Chapter 9.3). Where a schema `pattern` declares them (Chapter 14.4) it is exact;
otherwise it is made in process. An equality with another path the schema declares a string, or a string
or null, and an inequality with one it declares a string, are exact on Azure and on the emulator; so are
an equality and `<>` with a parameter, and an ordering against one is sent and checked as the rows arrive
on Azure and made in process on the emulator (8.7). `_ts` and `_etag` compare exactly with anything.

### `JSON_VALUE`: exact against unambiguous text

`JSON_VALUE` reads a property as text (Chapter 7), so `JSON_VALUE(…) = '30'` is true of the string
`"30"` *and* the number `30`. An equality against text that nothing but a string can render as is
sent exactly:

```sql
WHERE JSON_VALUE(c."DOC", '$.name') = 'Trail Blazer'
→ WHERE (c.name = @p0)
```

An equality against text a boolean renders as is sent as the string or the boolean, exactly. One against
text an integer renders as is sent as the string or a number equal to it, beside the property's presence,
and is rechecked — the number also matches a fraction whose double is 30, which Azure was not measured
returning as `30`; one against text only a double renders as, `'1.0E30'`, sends only that the property
is there, and is rechecked. On the emulator, which stores U+0000 as U+FDD0 `0` and U+FDD0 as U+FDD0 `1`
and compares what it is sent with that, a value holding either — a literal, a parameter, an `IN`
member, a `LIKE 'abc%'` prefix — is sent in that spelling, so `=`, `IN`, `<>` and the prefix answer
exactly; a value holding neither is sent as it is, and Azure is sent every value as written
(Appendix E):

```sql
WHERE JSON_VALUE(c."DOC", '$.code') = 'true'
→ WHERE ((c.code = @p0) OR (c.code = @p1))   -- "true", true

WHERE JSON_VALUE(c."DOC", '$.code') = '30'
→ WHERE (((c.code = @p0) OR (IS_NUMBER(c.code) AND (c.code = @p1))) AND IS_DEFINED(c.code))   -- "30", 30, then rechecked
```

An inequality against text only a string renders as is sent exactly, with the accessor's null guard;
against text a number or a boolean renders as — `<> '30'`, `<> 'true'` — a weakening is sent and the
inequality rechecked, since the service's `30 != "30"` is true of a stored 30. An ordering against a
string is sent exactly where every number's text and every boolean's falls on one side of the literal,
SQL ordering text by code unit: a number's text — digits and `-` — sorts below the letters, and `true`
and `false` above the digits and the capitals, so `> 'Trail'` is sent with the booleans it keeps,
`< 'Trail'` with the numbers, and `> 'zzz'` keeps neither. Where a kind's renderings fall on both sides
— `> 'g'`, between `false` and `true` — or both kinds are kept, as by `< 'zzz'`, a weakening is sent and
the ordering rechecked. On the emulator, which orders a U+0000 inside a string as stored, an ordering is
sent only where nothing at the path can hold one (a `pattern`, Chapter 14.4); otherwise only the
property's presence is, and the ordering is rechecked. `LIKE` is sent as the narrowest test that says
its pattern where no number's text or boolean's can match it, and otherwise sends that the property is
there, and is matched in process:

```sql
WHERE JSON_VALUE(c."DOC", '$.name') <> 'Trail'
→ WHERE (IS_DEFINED(c.name) AND NOT IS_NULL(c.name) AND IS_PRIMITIVE(c.name) AND (c.name != @p0))

WHERE JSON_VALUE(c."DOC", '$.name') > 'Trail'
→ WHERE ((c.name > @p0) OR IS_BOOL(c.name))

WHERE JSON_VALUE(c."DOC", '$.name') < 'Trail'
→ WHERE ((c.name < @p0) OR IS_NUMBER(c.name))

WHERE JSON_VALUE(c."DOC", '$.name') LIKE 'Trail%'
→ WHERE STARTSWITH(c.name, @p0)

WHERE JSON_VALUE(c."DOC", '$.name') LIKE '3%'
→ WHERE IS_DEFINED(c.name)   -- then rechecked: a stored 30 renders as '30'
```

**If the container declares that the path holds a string** (Chapter 14), there is no second type to
disagree about: the comparison and the `LIKE` are sent as written, nothing is rechecked, and a row limit
travels with them. A comparison over an array's element, `$.tags[0]`, is decided as one over a property
nothing declares, whatever the container declares: a declaration states what a property holds, and none
reaches an element. An equality with text only a string renders as is sent exactly, and so is an ordering
the other kinds' renderings settle; any other ordering sends a weakening that tests the element's kind, as
a property's does, and is rechecked (Chapter 11.3).

**A function over `JSON_VALUE` runs in process unless the path is declared a string**, and a function
that counts, maps case or trims unless its characters are proved too (Appendix B.2). `UPPER`,
`LOWER`, `||`, `CHAR_LENGTH`, `SUBSTRING` and the rest read the *text*, so `UPPER(JSON_VALUE(…))` is
`'TRUE'` for a stored boolean and `'30'` for a stored number. The service's string functions are
undefined over a number or a boolean, so the two would disagree for exactly those documents. The same
goes for a `CASE` or `COALESCE` that passes the value on. The property itself is still extracted at
the service, and only the function runs in process:

```sql
WHERE UPPER(JSON_VALUE(c."DOC", '$.status')) = 'OPEN'
→ Cosmos:     … WHERE IS_DEFINED(c.status)
  In process: UPPER(status) = 'OPEN'
```

Declaring the path a string of ASCII characters (Chapter 14.4) sends the whole comparison:
`WHERE (UPPER(c.status) = @p0)`. Declared a string and nothing more, the fold still runs in process:
Calcite writes `ß` as `SS` and the service leaves it. `UPPER(…) LIKE '%ABC%'` is sent the same way
(8.2), where the proof rules out U+0000 too: over `^[ -~]*$` it is `WHERE CONTAINS(UPPER(c.status), @p0)`,
and nothing is rechecked. A `LIKE` with no function beneath it
needs only the type: `LIKE 'Trail%'` over a declared string is `WHERE STARTSWITH(c.name, @p0)`.

### `RETURNING`: exact

A comparison through a typed accessor compares the stored value directly, and is exact:

```sql
WHERE JSON_VALUE(c."DOC", '$.price' RETURNING INTEGER) > 1000
→ WHERE (c.price > @p0)
```

Two typed accessors of one type compared with each other — `INTEGER` or `BIGINT`, `DOUBLE` or `FLOAT`, or
`BOOLEAN` — are sent as the comparison of the two properties where the schema declares both of that kind,
numbers or booleans (Chapter 14), and every number the two readings read, they and the service read alike:
an integer within 2^53 of zero, and a fraction by its double; so is the text's cast to `INTEGER`, `BIGINT`
or `BOOLEAN` against such an accessor of its type or another such cast. `INTEGER` reads no number past its
range, so it is sent over any numbers; `BIGINT`, `DOUBLE` and `FLOAT` over numbers the schema bounds within
2^53 of zero. Two `TINYINT` accessors are read as unsigned bytes, -1 above 0, where the service compares
them by value, so they are sent under `=` and `<>` where the schema declares both integers, and under every
comparison where it declares both from 0. Over integers it declares within an `INTEGER`'s range, two
`RETURNING INTEGER` read every document as the service does:

```sql
WHERE JSON_VALUE(c."DOC", '$.stock' RETURNING INTEGER) < JSON_VALUE(c."DOC", '$.reorder' RETURNING INTEGER)
→ WHERE (c.stock < c.reorder)
```

Past 2^53 a `DOUBLE` or `FLOAT` reading reads every integer as its double, where the service compares the
integer it holds, and the plan does not yet prove a `BIGINT` comparison there, so over integers nothing
bounds a `BIGINT`, `DOUBLE` or `FLOAT` comparison is made in process (Chapter 23). So is one where the
schema declares one of the two properties to hold, in every document, a number its reading's type does not
read, past its range or a fraction whose double is not whole within it, which fails as Calcite does.
Elsewhere the service's answer stands on a document Calcite fails on, and that can be every document: a
`RETURNING` is read as a column of its type, which reads what the `RETURNING` does not box (Chapter 7.4),
so two `RETURNING SMALLINT` or `TINYINT` compared are sent, and so are two `RETURNING BIGINT` over integers
within an `INTEGER`'s range and two `RETURNING DOUBLE` or `FLOAT` over integers bounded as above, though
Calcite fails on every document (Chapter 23).

This is the spelling to use for numbers that are stored as numbers. **Except `RETURNING DECIMAL`**,
which parses a stored string — `"2"` is 2 to it (Chapter 7) — as the cast to a number below does: only
the property's presence is sent, and the comparison rechecked in process.

**And except `RETURNING VARIANT`.** Calcite does not wrap the value it reads in a `VARIANT` box, so it
equals no value cast to `VARIANT`: `JSON_VALUE(c."DOC", '$.category' RETURNING VARIANT) = 'bikes'` is
false even where the category is `"bikes"`, where the service's `c.category = "bikes"` is true. Its
`IS NULL` is true where the property holds an object, which the service's null test is not, and an
item of it is null there too: `['a']` of it is null over `{"a": 1}`, where the service's `c.category.a`
is 1. So every filter over it runs in process, a comparison, a null test and a type test such as
`IS_STRING` alike, as does a comparison or a null test of an item of it, and the answer is Calcite's;
a type test of an item of it fails, as one of anything but `JSON_VALUE` or `JSON_QUERY` of a path does
(Chapter 23), and one of an accessor over it asks what the accessor reads (Appendix B.5). Nothing is
sent for it; the other conditions of the filter still are. In a select list it is computed in process
from the document too, and so is anything read through it; read through a connection, such a column
fails where the property holds a scalar, as Calcite's own `JSON_VALUE … RETURNING VARIANT` does, the
value being in no `VARIANT` box, and is null where it holds an array or an object.

**And except `RETURNING ANY`.** `JSON_VALUE(c."DOC", '$.category' RETURNING ANY)` is the scalar the
property holds, as the bare accessor reads it, and null where it holds an array or an object, which
the service holds as they stand. So whatever reads it is computed in process from the document, in a
filter and in a select list: a comparison, a null test, a cast of it to text and an item of it
alike, and the answer is Calcite's. An ordering of it fails where the property holds a string and
the other side a number, as Calcite's does.

**And `JSON_QUERY` typed `ANY` or `VARIANT`.** `JSON_QUERY(c."DOC", '$.category' RETURNING ANY)` is null
wherever the property holds a scalar, and the object or the array where it holds one, as
`RETURNING VARIANT` is. Its null test is sent as `JSON_QUERY`'s (8.4). An item of it reads the member's
path, so `JSON_QUERY(c."DOC", '$.o' RETURNING ANY)['n'] IS NOT NULL` answers over a document whose `o`
is an array, where Calcite fails (Chapter 23). Whatever else reads it is computed in process from the
document, a cast of it to text or to a boolean, compared or selected, and a comparison of it alike, and
the answer is Calcite's. Of the `VARIANT` one, a cast to text of it or of an item of it is computed in
process too, and fails where Calcite's does: over an object or an array, and over any member an item
finds. A `JSON_QUERY` returning another scalar type, a number, a boolean or a date, `RETURNING INTEGER`
among them, is computed in process wherever it stands, its null test too: Calcite's is null over a
scalar and fails over an object or an array. One returning an array or a map is read as the path
(Chapter 11), and answers where Calcite's fails over the other structure, an object for an array and an
array for a map (Chapter 23).

**And except `RETURNING ANY`.** Calcite's `JSON_VALUE(c."DOC", '$.a' RETURNING ANY)` is null where the
property holds an array or an object, where the service has the structure: its `IS NULL` is true over
`{"k": 1}`, which the service's null test is not, and an item of it, an accessor or a `JSON_QUERY` over
it is null there too. So every filter over it runs in process, as over `RETURNING VARIANT`, and so does
a filter over an item of it or an accessor over it, and the answer is Calcite's; a type test of an
item of it, or of an accessor over it, fails, as one through `RETURNING VARIANT` does. Nothing is sent
for it; the other conditions of the filter still are. In a select list it is computed in process from
the document too, and so is anything read through it.

### `CAST` to text: exact

`CAST(x AS VARCHAR) = 'text'`, over a document value, selects exactly the documents storing the
string `'text'` when no other JSON value renders as that text — so the cast is dropped and the
equality sent. This is what keeps a view's text columns filterable.

Over a promoted column, which holds the stored value as it is, Calcite casts a number and a boolean to
null, so `CAST(c."$.category" AS VARCHAR) = '30'` is true of the string `"30"` alone: it is sent
exactly, and routed (8.5).

Only a `VARCHAR` with no length. `CAST(x AS VARCHAR(3))` truncates and `CHAR(8)` pads, so
`CAST(x AS VARCHAR(3)) = 'bik'` is true of a stored `'bikes'` and is evaluated in process; the service
is sent only what it implies. The same holds for routing: a sized cast over the partition key does not
route (8.5).

### `CAST` to a number: the comparison over a stored number, then a recheck

`CAST(JSON_VALUE(c."DOC", '$.price') AS INTEGER) > 10` converts — `"30"` becomes 30, and `30.7`,
whose text is no integer, fails the statement (cast to `DOUBLE` to read it) — and the service cannot
reproduce a conversion. What the adapter can prove the comparison implies is that the property is there,
and that a stored number satisfies the comparison, so that is sent, and the cast is rechecked in process:

```
→ WHERE (IS_DEFINED(c.price) AND (NOT IS_NUMBER(c.price) OR (c.price > @p0)))
```

Against a literal past 2^53 only the property's presence is sent. Where the container declares the
property an integer (Chapter 14), the cast is the value itself, and the comparison is sent exactly. Casts
to `SMALLINT` and `TINYINT` (which wrap), `FLOAT` and `REAL` (which round), `DECIMAL` (which can raise)
and to a date send nothing, and run in process. A stored string is kept whatever it holds: no form the
service runs means what the conversion does over one, and only what is proved is sent (see Chapter 23).

`RETURNING DECIMAL` is the same conversion written as a clause:

```sql
WHERE JSON_VALUE(c."DOC", '$.body' RETURNING DECIMAL) = 2
→ WHERE IS_DEFINED(c.body)
  In process: the comparison, which keeps "2", " 2 " and "2.0"
```

A declaration that the property is a string does not make that comparison false: the clause reads the
string. A declaration that it is an integer sends it exactly, `WHERE (c.body = @p0)`. Where the clause
cannot hold the literal — `RETURNING DECIMAL(19, 18) = 50` — Calcite raises on every row, and so does the
statement.

If the values are numbers in the documents, prefer `RETURNING` to `CAST`: it is exact.

### Text that spells a number, a UUID or a date

A property holding `"00042"`, `"123e4567-…"` or `"2024-01-15"` is a string to Cosmos and a number, UUID
or date to the query. Comparing it as the latter has no Cosmos form — unless the container declares how
the value is written. Chapter 14 (numbers and UUIDs) and Chapter 15 (dates and times) cover what to
declare and what it unlocks; an instant such as `"2024-01-15T12:30:00Z"`, read through a parse, is
compared in process whatever is declared (Chapter 15.2).

## 8.4 `NOT` and nulls

SQL's comparison with a null is *unknown*, and a row is kept only where the whole predicate is true.
Cosmos's comparisons are two-valued — `!=` against a null is true — and the adapter adds guards so
the statement means what SQL means, in either polarity. `NOT (x = 1 AND y = 2)` keeps a row where `x`
is null and `y` is not 2, exactly as SQL does. You do not need to write anything for this; it is
mentioned so that the guards in a generated statement are not a surprise.

**Null means what the accessor reads as null.** `JSON_VALUE` is null for an object or an array as well
as for a missing property and a JSON null, `JSON_QUERY` is null for anything that is not an object or
an array, and a `RETURNING INTEGER` accessor is null for anything that is not a number. So `IS NULL`,
`IS NOT NULL` and the guard under a `NOT` carry the accessor's own test:

```sql
WHERE JSON_VALUE(c."DOC", '$.metadata') IS NOT NULL
→ WHERE (IS_DEFINED(c.metadata) AND NOT IS_NULL(c.metadata) AND IS_PRIMITIVE(c.metadata))

WHERE NOT (JSON_VALUE(c."DOC", '$.label') = 'bikes')
→ WHERE (NOT ((c.label = @p0) OR IS_NULL(c.label) OR NOT IS_DEFINED(c.label) OR NOT IS_PRIMITIVE(c.label)))
```

A `CASE` condition is evaluated as SQL selects an arm, whatever `NOT` encloses the `CASE`.

Two shapes in a `WHERE` have no guard that would make them right, and run in process instead.
`IS NULL` over a comparison — `(x <> 'a') IS NULL`, or `COALESCE(x <> 'a', FALSE)`, which expands to
one — asks where the comparison is unknown, and the service has no unknown to find. And a comparison
under a `NOT`, or an inequality, over a `CASE` or `COALESCE` — `NOT (COALESCE(x, 'none') = 'a')` —
would be guarded on `x`, which the `COALESCE` does not follow into null. In a `WHERE`, a comparison
over one that needs no guard, such as a plain equality, is sent as before.

**A comparison whose value is read, rather than its truth, runs in process where it can be null.** The
guards above make a comparison true or false exactly where SQL's is — and false where SQL's is
unknown, which a `WHERE` treats the same. A selected column, a grouping key and the operand of another
comparison do not:

```sql
SELECT c."id", c."$.category" = 'bikes' AS "isBike" FROM "products" AS c
→ Cosmos:     SELECT VALUE { "$f0": c.id, "$f1": @p0, "$f2": c.category } FROM products c
  In process: $f2 = $f1   -- null where category is null or missing, as SQL says

WHERE (c."$.category" <> 'bikes') = FALSE
→ Cosmos:     WHERE IS_DEFINED(c.category)   -- then rechecked in process
```

A comparison that cannot be null — over `id` or `_ts`, say — is still sent, and so is a `CASE`
condition, which selects an arm by its truth alone.

`IS TRUE`, `IS FALSE`, `IS NOT TRUE` and `IS NOT FALSE` reach the service over a boolean column —
`CAST(JSON_VALUE(…) AS BOOLEAN)` — where the container's schema says the path holds a boolean
(Chapter 14). The cast is then the stored value: `WHERE "Offline"` becomes `WHERE c.offline`,
`"Offline" IS TRUE` becomes `c.offline = true`, and `IS NOT TRUE` keeps a document with no `offline`
at all, as SQL does. Selected rather than filtered on, `IS TRUE` is sent in the form that is false for a
missing `offline`, since a column, unlike a `WHERE`, would read the service's *undefined* as null.
Without the declaration the cast parses text — `"TRUE"` is true to Calcite and a string to Cosmos —
and the test stays in process. Over a comparison, with a literal or a parameter, a truth test is sent
where the plan proves a form of it, as any condition is (8.1). In a filter Calcite rewrites
`IS DISTINCT FROM` and `IS NOT DISTINCT FROM` before the plan is made: against a value into
`(x = 'a') IS NOT TRUE` and `x = 'a'`, sent as any such condition is; against a parameter into a
condition holding the parameter's own null test, which the plan does not read, so the part holding it is
written whole by the adapter's older writer, as the optional filter `? IS NULL OR … = ?` is, and
evaluated in process where that writer refuses a part of it, on the emulator the null test of a parameter
that may hold text among them (Chapter 23). Beside it `IS DISTINCT FROM` holds `(x = ?) IS NOT TRUE`,
sent as any truth test is.

## 8.5 Partition routing and point reads

The partition key is the largest cost lever in Cosmos, and the adapter recovers it from the
predicate without being asked.

**Routing.** An equality on every partition key path, against a constant, confines the statement to
one logical partition:

```sql
WHERE c."$.category" = 'bikes' AND JSON_VALUE(c."DOC", '$.price' RETURNING INTEGER) > 1000
→ one partition, bikes only
```

The equality may be on the promoted column (`c."$.category"`) or on the path through `JSON_VALUE`. A
number pins the key only where the container's schema leaves it one value the comparison may keep, an
integer it declares or a value its `enum` or `const` lists: elsewhere Calcite compares a number by its
double, and the adapter does not yet route on one (Chapter 7.3). Through a cast to `DOUBLE`, a number may
be routed to a listed value's partition where the request then finds nothing (Chapter 7.3). A range or a
disjunction names no single value and does not route — though the service itself prunes an `IN` list
over the partition key to the partitions that hold its values. With a hierarchical key, pinning a prefix
of the paths routes to the partitions under that prefix.

Through `JSON_VALUE` the comparison is with the key's text, and text a number also renders as names two
partitions: `JSON_VALUE(c."DOC", '$.category') = '30'` matches a stored `"30"` and a stored `30`, so it
is not routed unless the container's schema declares the key a string (Chapter 14). A schema can route a
statement whose filter names no value at all: where the filter and the schema together leave the key one
value — `kind <> 'b' AND kind <> 'c'` over a required `kind` declared `enum: ["a", "b", "c"]` — the
statement goes to that partition.

**Point reads.** A lookup by `id` and a complete partition key, with nothing else in the predicate —
nothing the schema does not already make true of every document — is not run as a query at all. It
is a point read — `ReadItem`, about 1 RU, no query engine — against the 2.3 RU or more a query costs
at best (on the emulator an `id` or key holding U+0000 or U+FDD0 is queried instead, and not routed,
since its read was not measured in the spelling the emulator stores; Appendix E):

```sql
SELECT c."id", c."_ts" FROM "products" AS c
WHERE c."id" = 'bike-1' AND c."$.category" = 'bikes'
→ ReadItem("bike-1", partition "bikes")
```

A point read returns a whole document, so anything that is not a document stops it: an `ORDER BY`, a
row limit, a `GROUP BY` or an aggregate, a `SELECT DISTINCT`, an `UNNEST`, or a computed column in the
select list. Selecting columns that are the stored value at a path is fine — the promoted columns and
the service's own are taken out of the document after it is read. Compare the promoted columns
(`"id"` and the partition key column) for a point read; a cast or a `JSON_VALUE` over the partition key
still routes, but is not used to recover a read.

**`DOC` and `*` are queries.** The document column is the JSON the service sent, and the service
does not send a document the same way twice: measured on the emulator, a read returned it in the
order it was written and with a `_self` property, and a query reordered and without one. A read
would make `DOC` a different string
according to whether the statement named an `id`, so selecting it runs the lookup as a query, still
routed to one partition. So does any `JSON_VALUE` or `JSON_QUERY`, with `RETURNING` or without: each
is read through a guard the document alone does not carry — `IS_NUMBER(c.price) ? c.price : null` for
`RETURNING INTEGER`, which reads an object there as null (Chapter 7).

**A point read with something more.** `WHERE id = 'x' AND pk = 'y' AND deletedAt IS NULL` — the
shape of every by-id lookup through a soft-delete view — cannot be a point read as written, since a
read applies no predicate. The planner also considers reading the document and applying the extra
condition in process, and chooses between that and the query by what each costs for the container's
document size: a point read wins for small documents and loses for very large ones.

The predicate that counts is the whole statement's, wherever it was written. A view's own `WHERE`
and the `id` and partition key equalities written against the view are one predicate to the
service, and a lookup through the view is not read blind any more than the conjunction written out
by hand would be.

**A set of ids.** `WHERE c."id" IN ('a', 'b') AND c."$.category" = 'bikes'`, with nothing else, can be
answered with `ReadMany` — one request for the set. The planner prices it against the query. The same
clauses stop it as stop a single read; `ReadMany` returns a row per document, so a `SELECT DISTINCT`
over the set runs as a query, which returns a row per value.

## 8.6 Projections

A select list becomes a Cosmos object constructor, and the service returns only what it names:

```sql
SELECT c."id", JSON_VALUE(c."DOC", '$.name') AS "name", JSON_VALUE(c."DOC", '$.price' RETURNING INTEGER) * 2 AS "double"
FROM "products" AS c
→ SELECT VALUE { "id": c.id, "name": (IS_PRIMITIVE(c.name) ? c.name : null), "double": ((IS_NUMBER(c.price) ? c.price : null) * @p0) } FROM products c
```

Selecting only what you need matters more here than in a relational database. A Cosmos document
comes back whole unless the statement says otherwise, and selecting `DOC` — or `*` — means every
property of every matching document crosses the network, along with six system properties the
service adds to each.

**A projection is pushed piece by piece.** Where part of a select list renders and part does not, the
renderable expressions are sent and the rest computed in process from what comes back. Inside a single
expression, the largest renderable sub-expressions are sent: for
`CAST(JSON_VALUE(c."DOC", '$.n') AS DOUBLE)`, the service extracts `c.n` and only the cast runs in
process — the document is not shipped to supply one value. Each reading of a path is its own
sub-expression: `JSON_VALUE(c."DOC", '$.price')` and `JSON_VALUE(c."DOC", '$.price' RETURNING INTEGER)`
in one select list are sent as two columns, each read as its own type.

**Some projections are read rather than rendered.** A cast to text over a document value, a
`JSON_QUERY`, a declared UUID or a stored geography is sent as the plain property and converted as it
is read, by the same code Calcite would have used in process. The result is identical and the
projection still pushes.

**A function over `JSON_VALUE`, or a `COALESCE` or `CASE` passing one out, is computed in process
unless the path is declared a string** (8.3), and a function that counts, maps case or trims unless its
characters are proved too (Appendix B.2). The property is still extracted at the service and
rendered as text on the way back, so the document is not shipped:

```sql
SELECT UPPER(JSON_VALUE(c."DOC", '$.name')) AS "name" FROM "products" AS c
→ Cosmos:     SELECT VALUE { "$f0": (IS_PRIMITIVE(c.name) ? c.name : null) } FROM products c
  In process: UPPER($f0)
```

**A projection that would read as nothing is declined while planning.** A column of a SQL type the
reader has no conversion for — an `INTERVAL`, an unsigned integer, a time with a time zone — is never
sent: it is computed in process instead. Nothing reachable produces one today; the check exists so a
future case fails while the statement is prepared rather than after rows have started arriving.

## 8.7 Parameters

Parameters are written as `?` and bound positionally, here over a container whose schema declares
`category` a string (Chapter 14):

```csharp
command.CommandText = """
    SELECT c."id" FROM "products" AS c
    WHERE JSON_VALUE(c."DOC", '$.category') = ? AND JSON_VALUE(c."DOC", '$.price' RETURNING INTEGER) > ?
    ORDER BY c."_ts" DESC
    OFFSET ? ROWS FETCH NEXT ? ROWS ONLY
    """;

foreach (var value in new object[] { "bikes", 1000, 20, 10 })
{
    var parameter = command.CreateParameter();
    parameter.Value = value;
    command.Parameters.Add(parameter);
}
```

A parameter is sent as a Cosmos parameter, exactly as a literal of the same type would be. That
includes the row limit — `OFFSET ? ROWS FETCH NEXT ? ROWS ONLY` becomes `OFFSET @p0 LIMIT @p1` — so one
prepared statement serves every page. A parameter of an interval, a date or a time, a `UUID`, a binary
type, an array, a multiset or a map is never sent, as no literal of one is: what reads it is computed in
process. A `UUID` compared with a property declared to spell one is the exception, sent in that spelling
(Chapter 14.2), and so is a date or an instant compared with a property declared to spell a calendar date
and read with `SAFE_CAST` or `TRY_CAST`; one read with a plain `CAST` is computed in process but in a
condition Chapter 23 names, where it is sent in that spelling too (Chapter 15.3).

**A comparison with a parameter is reasoned as one with a literal is** (8.1). It is sent in a form the
plan proves keeps exactly the rows SQL keeps for every value of its type; or for every value with nothing
at or above U+D800, the value deciding when it arrives and the rest checked in process (below); or, where
neither is proved, the comparison stays in process and only what the plan proves it implies is sent: for
`<>` over a property that may hold a number or a boolean, and on Azure for an ordering over one whose
declared strings stay below U+D800 (an `enum` or a `pattern`, Chapter 14.4), that it holds another kind or a
string that compares so with the value, as against text a number renders as (8.3); for `<>`,
`(IS_DEFINED(c.type) AND (NOT IS_STRING(c.type) OR (NOT IS_NULL(@p1) AND (c.type != @p0))))`. A
condition holding a `UUID` cast compared with a parameter, or a term the plan does not read — a date read
through `SAFE_CAST` or `TRY_CAST`, a geography or full-text test, a function such as `FLOOR`, a `CASE` whose
value is compared or tested, a unary minus, a `CARDINALITY`, a `COALESCE` or `CASE` as an operand of
arithmetic, or a term over an element of an array read `RETURNING ANY ARRAY` or `RETURNING VARIANT ARRAY`
(Chapter 11.2) — is the exception, written whole as the adapter wrote it before (Chapter 23). So a comparison
the plan cannot prove is computed in process where it was sent: a `REAL` one over a property that may hold a
number, which Calcite compares as floats where the service compares the double it is sent, and which fails
as Calcite does over a stored number, string or boolean (Chapter 7); a `DOUBLE` or `FLOAT` one over a
property that may hold an integer past 2^53, which Calcite reads as its double; a `TINYINT` one, which
Calcite compares as an unsigned byte, failing as Calcite does since `RETURNING TINYINT` boxes no number, but
an equality over a property the schema declares an integer, a number whose `minimum` is 0 or more or
something other than a number; arithmetic over a number, or a numeric function of one, as against a literal
(8.8); on Azure, `REVERSE` of a property compared with one, but an ordering beneath `AND` and `OR` alone
(Appendix B); the document column, `DOC`, compared with one, whose text the service holds no expression of
(Chapter 7.2); a `BIGINT` one over a property that may hold a number past 2^53, which the plan does not yet
prove; a `VARIANT` one, the partition key column's, which Calcite fails to compile as an ordering and, as an
equality, compares otherwise than the service through Calcite's own driver; an array, a multiset or a map
ordered against one; and a calendar date read through a plain cast (Chapter 15.3).

**A number is sent as one Cosmos reads as itself.** Cosmos reads a number written with a decimal point
as a double, and keeps a stored integer exact. So a whole number beyond 2^53
(9,007,199,254,740,992) that a double does not hold — `1152921504606846977` — is sent as a 64-bit
integer, which compares exactly; sent with a point, it would match the document holding
`1152921504606846976` instead. A number no value Cosmos reads is — a fraction a hair from a whole number,
`2.9999999999999999`, which a double reads as 3 — is compared in process, a literal's or a `DECIMAL`
parameter's, the plan proving no `DECIMAL` comparison with a parameter; in a condition Chapter 23 names,
such a parameter's value fails the statement.

**A parameter compared as text is checked when the statement runs.** Whether a text comparison can be
exact depends on the value — `'bikes'` can be, `'30'` cannot (8.3) — and on the characters either side
holds: a parameter may hold any character, and the service orders strings by code point where SQL orders
them by UTF-16 code unit, which part where an emoji meets a character from U+E000 (Chapter 9.3). Against a
value with nothing at or above U+D800 the two agree whatever the path holds, so a comparison of `id`, or
of `JSON_VALUE` over a path declared a string, with a parameter is sent as it is, `WHERE (c.name > @p0)`,
and the value decides when it arrives: below the line it is exact; otherwise the statement is sent with
the comparison weakened to a bound made from the part of the value below U+D800 — every string SQL keeps
satisfies it — and the rows are rechecked in process. A value holding a lone surrogate, which no statement
can carry, is answered the same way: only a bound made from the part below U+D800 is sent, never the
value, and the rows are rechecked against the value as it was bound, unit by unit, as SQL compares it.
Where the conjunct holds the value elsewhere too, as the keyset seek's equality does, the conjunct is sent
as `true` in a statement read for it alone, and rechecked whole; and a weaker form sent for a comparison
kept in process that names such a value is sent as `true`, Calcite's filter above checking the rows.
Beneath a `NOT`, in a `CASE`, beneath a truth test but `IS TRUE` or in `IS [NOT] DISTINCT FROM`, beneath an
aggregate such as `COUNT(*)`, a grouping, a `DISTINCT` or a ranking, in a join's looked-up side, or in a
condition Chapter 23 names, which is written whole as before, such a value may still fail the statement by
name (Chapter 22), and a parameter of a sized type, `VARCHAR(2)` say, holds its value cut to that length,
which may leave half of a character beyond U+FFFF where a whole one was bound. A `pattern`
declaring the path's characters (Chapter 14.4) makes it exact when the plan is made. A comparison is sent
this way wherever `AND` and `OR` alone lead to it from a conjunct of the `WHERE` — the keyset seek past two
keys of Chapter 9.5 among them — and the reader rechecks that conjunct whole, comparing each comparison
with a text parameter in process and reading back what the service answered for the rest of it. Under a
`NOT` the comparison is made in process, the service sent `IS_DEFINED(…)` for the path: a weaker comparison
there would make the condition stronger. A grouping, a `DISTINCT` or a ranking over such a filter runs in
process too, there being no row of the comparison's left to recheck. Comparisons with parameters over
`_ts`, `_etag` and the `RETURNING` accessors of a type that is sent are exact already, but those named
above.

On the emulator, which stores U+0000 as U+FDD0 `0` — above every character from U+0001 to U+FDCF, where
SQL puts U+0000 first — and compares what it stores, a text ordering (`<`, `<=`, `>`, `>=`, `BETWEEN`) over
a property that may hold U+0000 is made in process, against a parameter, a literal or another property
alike: `id` and a property declared only `"type": "string"` among them. Over a property whose schema keeps
U+0000 out, a `pattern` such as `^[\u0001-\uD7FF]*$` (Chapter 14.4), one against a literal or another such
property is sent as above; one against a parameter, which may hold U+0000, is made in process whatever
the value. Its other escape, U+FDD0 as U+FDD0 `1`, keeps the order. An equality, `IN` and `<>` are
unaffected: the emulator's spelling is one-to-one, so a comparison with a parameter by one of them is sent
where it is on Azure, its value written in that spelling when the statement runs. Azure stores every
string as written and is unaffected (Appendix E).

**A parameter is the value of its type.** Calcite gives `?` the type of what it is compared with, and
compares the value bound as a value of that type, whichever driver bound it. Through Calcite's own JDBC
driver, `jdbc:calcite:` opened in process (Chapter 21.7), the value arrives as the caller bound it and
is converted when a row reads it: a `long` bound to a `DOUBLE` parameter compares as its double, so
2^53 + 1 is 2^53; a number bound to a text parameter compares as Java writes it, `30` as `'30'` and
`1e20` as `'1.0E20'`; a string bound to a number compares as the number it spells; a long past an
`INTEGER` wraps, and a double bound to a `BIGINT` is cut to its whole part. The ADO.NET driver converts
the value to the type before Calcite sees it, by rules of its own: it rounds `1.5` to `2` for a
`BIGINT`, and refuses a long past an `INTEGER`. A string is held to its type's length too: compared with
`JSON_VALUE(… RETURNING VARCHAR(1))`, `'ab'` is `'a'`, and against a `CHAR(3)` `'a'` is `'a  '`. The
adapter sends the value Calcite compares, converted by Calcite's own conversion and truncated or padded
the same way, so the service keeps the rows SQL does.

**A value Calcite cannot convert to its parameter's type fails the statement** when it runs, as Calcite's
own plan fails reading it: a string that spells no number bound to a numeric parameter, a NaN or an
infinity bound to a numeric one, anything but a value of its type bound to a `BOOLEAN`, a `UUID`, a date
or a timestamp one (Chapter 22). Calcite fails only once a row reaches the parameter's reading, and the
adapter before anything is sent, whether the request reads the parameter or drops what does (Chapter
14.2). So it fails where Calcite answers: where there is no row, the `WHERE` keeps none or a page begins
past the last row, for a parameter in the select list; where no row reaches the `CASE` condition or arm that
reads the parameter; and where Calcite's own planning drops a reading the adapter keeps. Where the plan has
already proved the statement keeps no document (Chapter 14.2), a value only a row reads is not read and it
answers no rows, where Calcite fails reading a row; and an interval the text leaves out that does not end in
a month is not converted, so where something reads its value, bound to a null or a value of another class,
it answers where Calcite fails.

**A number that is NaN or an infinity fails the statement.** A finite value can become an infinity in
the conversion: through Calcite's own driver, the string `'1e400'` bound to a `DOUBLE` parameter, or the
double `1e39` bound to a `REAL` one, is +Infinity. A parameter of type `ANY` or `VARIANT` passes
Calcite's conversion as bound, a NaN included. The Cosmos DB SDK writes such a number as a JSON string,
which the service would read as a string, so a statement whose request reads the parameter fails when it
runs, where Calcite may answer: it compares with an infinity and projects one (Chapter 22). Through the
ADO.NET driver a value past the type's range arrives as the infinity, which Calcite cannot convert, so
through it both fail, and a `VARIANT` placeholder takes no value but null. A constant that folds to a
NaN or an infinity, `CAST('NaN' AS DOUBLE)`, is computed in process.

**Two values that may both be a JSON null are compared in process** where equal values satisfy the
comparison — `=`, `<=`, `>=` — as in `JSON_VALUE(c."DOC", '$.t') = JSON_VALUE(c."DOC", '$.u')` over paths
a schema declares a string or null. Cosmos holds a JSON null equal to a JSON null; SQL's comparison with a
null is unknown, and keeps nothing. `<`, `>` and `<>` agree and are sent.

**A parameter bound to `NULL` keeps no row a comparison with it decides**, as SQL says. It arrives at
Cosmos as a JSON null, which Cosmos compares as a value — `c.t = null` is true of a document storing a
null, and `c.t != null` of every other — so where the operator would keep a row for it, the statement
tests the parameter beside the comparison, over a property that may hold a null as here:

```sql
WHERE JSON_VALUE(c."DOC", '$.t') = ?
→ WHERE (NOT IS_NULL(@p1) AND (c.t = @p0))

WHERE NOT (JSON_VALUE(c."DOC", '$.t') = ?)
→ WHERE (NOT ((c.t = @p0) OR … OR IS_NULL(@p1)))
```

`<` and `>` need no test where they are not negated, nor `<=` and `>=` where they are: Cosmos answers
them as SQL keeps them already. Over a property that holds no JSON null — `id`, `_ts`, one declared a
string — `=`, `<=` and `>=` need none either, Cosmos keeping no document for a null bound to them, while
`<>` still does, since `!=` is true of every value against a null. The test is sent only where SQL's null
needs it, and reads the same value as the comparison, deciding nothing unless it is null.

**A parameter Calcite cannot type needs a cast to plan** — `CAST(? AS VARCHAR)` — but a comparison with a
cast parameter is Calcite's own, computed in process: the plan reads no parameter inside a cast. A `UUID`
read from a property declared to spell one and compared with a cast parameter is still written as before
(Chapter 14.2), and a cast between two precisions of one date or timestamp type, `CAST(? AS TIMESTAMP(3))`,
is read as the parameter. Where a parameter can take the type of what it is compared with, leave it uncast.
A parameter's value also does not route the statement to a partition the way a literal does: routing is
decided while the plan is made, from constants.

A geography parameter is bound as the GeoJSON object it represents (Chapter 18).

## 8.8 What runs in process, and why

These are evaluated by Calcite rather than by the service. None of them is an error; each costs the
documents it has to read.

| construct | reason |
| --- | --- |
| a function with no Cosmos counterpart (`LPAD`, `MD5`, `REGEXP_LIKE`, …) | nothing to render it as — [Appendix B](appendix-b-functions.md) lists them |
| a JSON path with a wildcard, descent or filter | no Cosmos path expresses it |
| `LIKE` with a `[` no equality, `STARTSWITH`, `ENDSWITH` or `CONTAINS` says, `ESCAPE`, a computed pattern or U+0000 in the pattern | Cosmos reads `[…]` as a range, and Calcite reads U+0000 as an escape; a `]` that closes none and a backslash are themselves to both |
| `LIKE` with a `_` in a filter, over a string that may hold a line terminator | the service's `_` matches one, and Calcite's never does (8.2); in a select list it is sent (Chapter 23) |
| `CAST` to a sized or numeric type in a projection; there, a number's or a boolean's to text, and to `VARIANT` an array's, the document's or that of a text nothing proves a string; and a sized one in a comparison | it converts, and the service would not; `VARCHAR(3)` truncates |
| `CAST` to `VARIANT` in a projection of a number that is no `BIGINT`, `CAST(5 AS VARIANT)` | Calcite's box holds the number's type, and a box equals only a box of its own type; the service's answer is read back as a `BIGINT` where it is a whole number and as a `DOUBLE` otherwise |
| a comparison with a computed number cast to `VARIANT`, `CAST(n + 1 AS VARIANT) = CAST(5 AS VARIANT)`, beneath a `COALESCE` or a `CASE` too | Calcite compares the boxes' types as well as their values, and the service, sent the bare comparison, the values alone |
| a `DECIMAL` of a scale in a projection, `7.50` or `CAST(7 AS DECIMAL(12, 2))` | the service sends the number back without the trailing zeros of its scale, `7.5` and `7` |
| `JSON_VALUE(… RETURNING DECIMAL)`, anywhere but the property's presence a comparison through it sends | it parses a stored string, and the service has the string (Chapter 7) |
| `JSON_VALUE(… RETURNING ANY)`, and anything read through it, in a filter or a select list | it is null over an array or an object, which the service holds as they stand (8.3) |
| `JSON_QUERY(… RETURNING ANY)` and `RETURNING VARIANT`, read but by its null test or an item of it | it is null over every scalar, which the service holds as it stands (8.3) |
| a cast to text of an item of `JSON_QUERY(… RETURNING VARIANT)` | the cast fails over any member it finds (8.3) |
| `JSON_QUERY` returning another scalar type, a number, a boolean or a date, wherever it stands, its null test too | it casts the structure: null over a scalar, and it fails over an object or an array (8.3) |
| `JSON_VALUE(… RETURNING VARIANT)` in any filter: a comparison, a null test or a type test; an item of it compared or tested for null | Calcite holds its value in no `VARIANT` box, so it equals no value cast to one, and it is null over an object, as an item of it is, where the service compares and tests the stored value (8.3) |
| `JSON_VALUE(… RETURNING ANY)` in any filter, and an item of it, an accessor or a `JSON_QUERY` over it | Calcite's is null over an array or an object, as what is read through it is, where the service has the structure (8.3) |
| a number literal a double reads as another whole number, `2.9999999999999999` | Cosmos reads it as a double, 3, and no value it can be sent is the number (8.7) |
| `IS TRUE` and `IS FALSE` the plan proves no form of | null-versus-absent behaviour not measured |
| `IS NOT DISTINCT FROM` a parameter, and the null-test half of `IS DISTINCT FROM` one, where the older writer refuses a part of it | the parameter's own null test, which Calcite's rewrite holds, is a term the plan does not read (8.4) |
| a string function, `\|\|`, or a `CASE`/`COALESCE` arm over `JSON_VALUE`, where the path is not declared a string | the function reads the text, and the service the stored number or boolean (8.3) |
| `UPPER`, `LOWER` and the case-insensitive `LIKE` rewrite over a string not proved ASCII, but `LOWER` over one holding no other character than ASCII and those from U+E000 up, and on Azure both over one holding no other character than ASCII and those beyond U+FFFF; `CHAR_LENGTH`, the library's `LENGTH`, `SUBSTRING`, `LEFT` and `RIGHT` over one that may hold a character beyond U+FFFF; `TRIM` over one that may hold a tab or other white space | Calcite's functions are Java's and the service's its own, and they part over those characters (Appendix B.2) |
| `REPLACE`, and a `LIKE` of the `'%abc%'` shape, over a string that may hold U+0000 | Azure reads the string only up to its first U+0000 in those (Appendix B.2) |
| `REPLACE` whose search may be empty; `REPEAT` without a literal count, or over a subject not proved short enough for the repetition to stay within 10,000 code points; the `CONCAT` of the PostgreSQL, SQL Server and Oracle libraries | the service answers undefined where Calcite answers the subject, the repetition past 10,000 code points, or the string beside a null (Appendix B.2) |
| `REPLACE` whose search may hold U+0000 | the service answers otherwise than Calcite over such a search, and Azure fails the statement over some (Appendix B.2) |
| `POSITION` whose pattern is not proved a string of ASCII that holds something — a literal, or a `required` path whose `enum` lists only such strings; a literal beside a path in `CONCAT` or `\|\|` that is empty or holds anything beyond ASCII, but on Azure one in `CONCAT` holding U+0000 or characters from U+E000 up; `REPEAT` of a literal string; on the emulator, `REPEAT` of a count of 0 | the service's answers were measured with such patterns, literals, subjects and counts alone (Appendix B.2) |
| `SUBSTRING` of a length below 0 | Calcite raises, where the service answers the empty string (Appendix B.2) |
| a `U&` literal holding a lone surrogate, and a property or a selected column whose name holds one | the SDK cannot encode it |
| on the emulator, a constant holding U+0000 or U+FDD0, or a parameter that may hold text anywhere but a comparison with a stored value: a selected column, a `CASE` arm, a `COALESCE` fallback, a function's operand, a `REPLACE` replacement, a generic `LIKE` pattern | the emulator stores both characters in another spelling, and a raw U+0000 it returns fails the statement (Appendix E); a full-text function or `REGEXMATCH` given such a parameter has no body in process and fails the statement there. Azure sends them all |
| on the emulator, a property or a selected column whose name holds U+0000 or U+FDD0 | the emulator stores a name in that spelling too, so the name written as it is reads nothing; read over the whole document. A table column so named cannot be read there at all |
| on the emulator, `CHAR_LENGTH`, `LENGTH`, `SUBSTRING`, `LEFT`, `RIGHT`, `REVERSE`, `POSITION`, `REPLACE`, `\|\|`, `REPEAT`, and a `LIKE` whose pattern holds `_`, `0` or `1` beyond a prefix, over a string that may hold U+0000, U+FDD0 or another character from U+E000 up | the emulator's functions work on the two units it stores each escape as, and count, cut and match them as two (Appendix B.2) |
| a column computed from parameters alone, such as `UPPER(CAST(? AS VARCHAR))` | the service would hand back what it was sent, and a parameter holding a lone surrogate could not be sent |
| an integer or `DECIMAL` division | Calcite truncates or rounds in the operands' type; the service divides in doubles |
| `+`, `-`, `*` or `%` with a decimal fraction, such as `price * 1.1`, but over the element of an `ANY` array (11.2) | Calcite computes it exactly; the service in doubles, where `1.1` is not exact |
| `%` or `MOD` compared in a filter, `MOD(n, 3) = 1`, but in a condition the adapter's older writer keeps (Chapter 23) or over the element of an `ANY` array (11.2) | Calcite raises at a zero divisor, where the service does not, and Azure takes a `BIGINT`'s remainder in doubles past 2^53. A selected remainder is sent, as a selected sum is |
| a comparison selected, grouped by, or compared with something, where it can be null | the service's comparison is false where SQL's is null (8.4) |
| `<`, `<=`, `>`, `>=` or `=` between a computed value — arithmetic, a function, a `CASE` — and a path or another computed value, where either side may be null | where SQL reads null the service may hold a JSON null or another value, and compares it: a `CASE` writing `NULL` against a null property is true there |
| `GROUP BY` or `DISTINCT` over `JSON_VALUE`, where the path is not declared a string | Calcite groups the text, the service the value — `30` and `"30"` are one group or two (Chapter 10) |
| `JSON_VALUE` or `JSON_QUERY` over the result of `JSON_VALUE`, over `id`, `_etag` or another column read as a string, over `_ts` or a partition key column, or over an array's element | Calcite parses the text as a document; the service has the value. Over an element that is no string, and over `_ts` or a partition key column, which hold no text, the statement fails, as in Calcite, and in a condition over an element of a `VARIANT` array it fails over a string too, where Calcite answers (Chapter 11.2) |
| `JSON_VALUE(JSON_QUERY(…, '$.p'), '$')`, and the same over a view's or a lateral's column holding a `JSON_QUERY` | the query is null over a scalar and the value null over an object or an array, so it is null whatever is stored, and a type test of it asks the query: `IS_DEFINED` is true over an object or an array alone |
| `IS NULL` over a comparison, and `COALESCE(comparison, …)` | the service has no unknown to test for (8.4) |
| a comparison under a `NOT`, or an inequality, over a `CASE` or `COALESCE` | no guard follows the `CASE` into null (8.4) |
| `SUBSTRING` without a length, `TRIM` of other characters, `TRUNCATE`/`ROUND` to decimal places | the Cosmos forms are not verified |
| `SUBSTRING`, `LEFT` or `RIGHT` whose start, length or count is not a literal — a column, a parameter, a `POSITION` — and a string function over the `VARIANT` partition key column | the service's answers were measured with literal bounds and over text alone (Appendix B.2) |
| an array literal, `ARRAY['x', 'y']` | not rendered yet — so functions taking one stay in process too |
| a relational join, `UNION`, `INTERSECT`, `EXCEPT` | no Cosmos equivalent (Chapter 12) |
| a subquery (`EXISTS`, `IN (SELECT …)`) | Cosmos subqueries are document-scoped only |

**Out-of-domain arithmetic fails the whole statement.** `SQRT(-1)`, `ASIN(2)` and `ACOS(2)` make Cosmos
reject the query, where Calcite would produce `NaN` for that row. In a filter such a call is sent only
where what is known of its operand keeps it within the domain, and is computed in process elsewhere. In a
projection it is pushed anyway, consistently with how `SQRT` always has been; if your data can produce
such inputs, keep them out with a condition in the `WHERE` that the service is sent whole. A `CASE` around
the call guards it only where the service is sent the whole `CASE`.

**Integer overflow is computed, not wrapped.** Cosmos does arithmetic in doubles, so
`price * 100000000` is the true product. Calcite's `INTEGER` arithmetic wraps where SQL would raise,
so the two disagree once a result passes about two billion. A filter over such arithmetic is computed
in process, against a literal or a parameter, the plan not yet proving that a sum stays within its type,
so it keeps what Calcite keeps; a selected product is pushed, and fails the statement, not being an
`INTEGER`. A condition the adapter's older writer keeps whole (8.7) takes its arithmetic to the
service, and parts from Calcite where a result leaves its type. If your data can get there, make an
operand a `DOUBLE` — `CAST(100000000 AS DOUBLE)`. Reading the value `RETURNING BIGINT` pushes the same
way, but in process it fails for every value within an `INTEGER`'s range (Chapter 7).

---

[← Previous: Tables, columns and documents](07-row-model.md) · [Contents](README.md) · [Next: Sorting and paging →](09-sorting-and-paging.md)
