# 10. Aggregation

Cosmos has `GROUP BY` and five aggregate functions — `COUNT`, `SUM`, `MIN`, `MAX` and `AVG`. An
aggregate pushed down returns one row per group; in process it returns every document first. This
chapter describes which aggregates push and why some do not.

## 10.1 What pushes

```sql
SELECT c."$.category" AS "category", COUNT(*) AS "n"
FROM "products" AS c
GROUP BY c."$.category"
→ SELECT (IS_DEFINED(c.category) ? c.category : null) AS "category", COUNT(1) AS "n"
  FROM products c GROUP BY (IS_DEFINED(c.category) ? c.category : null)
```

| aggregate | pushes |
| --- | --- |
| `COUNT(*)` | always |
| `COUNT(x)` | where `x` cannot be null (Calcite then rewrites it to `COUNT(*)`) |
| `SUM(x)`, `AVG(x)` | only where `x` cannot be null; with no `GROUP BY`, a `SUM` beside a `COUNT(*)` (10.2) |
| `MIN(x)`, `MAX(x)` | where `x` is never a JSON null and holds one type; for a string whose characters nothing declares, and an integer nothing bounds, ungrouped and checked as the row arrives (10.2) |
| `EVERY(b)`, `SOME(b)`, and the libraries' `BOOL_AND`, `BOOL_OR`, `BOOLAND_AGG`, `BOOLOR_AGG`, `LOGICAL_AND`, `LOGICAL_OR` | in process, over a boolean the schema declares too: each is Calcite's `MIN` or `MAX` of the boolean, and the adapter does not yet read it as one |
| `COUNT(DISTINCT x)` | the de-duplication pushes as a `GROUP BY x`, where `x` would push as a key; the count finishes in process over one row per value |
| `SELECT DISTINCT …` | as Cosmos `SELECT DISTINCT` |
| a grouping key or `DISTINCT` column of `JSON_VALUE` read as text | where the path is declared a string (Chapter 14); in process otherwise (10.6) |
| a grouping key that is a comparison, or arithmetic with a decimal fraction | in process over the values it reads (Chapter 8) |
| `GROUP BY ROLLUP (…)`, `CUBE`, `GROUPING SETS` | the finest grouping pushes; the roll-up finishes in process |
| `HAVING` on a grouping key | moved below the grouping, as a `WHERE` |
| `HAVING` on an aggregated value | in process, over one row per group |
| `agg(x) FILTER (WHERE …)`, `SUM(DISTINCT x)` | in process |
| anything else (`STDDEV`, `LISTAGG`, …) | in process |

A grouped statement cannot also carry an `ORDER BY` (Chapter 9), so a grouped and sorted query
groups at the service and sorts the groups in process.

## 10.2 Why value aggregates need a non-nullable input

Cosmos aggregates do not share SQL's null handling. Measured over the values `10`, `20`, `null`, `5`
and two documents without the property:

| expression | Cosmos | SQL |
| --- | --- | --- |
| `COUNT(1)` | 6 | 6 |
| `COUNT(c.v)` | 4 — it counts the JSON `null` | 3 |
| `SUM(c.v)` | *undefined* | 35 |
| `AVG(c.v)` | *undefined* | 11.67 |

So pushing `SUM` over a property that might be null or missing would return nothing where SQL returns
a number. The adapter pushes value aggregates only over inputs that cannot be null. A document
property is nullable as far as the planner knows, so in practice:

- **`COUNT(*)` always pushes.** This is the most common aggregate and it is unaffected.
- **`SUM` and `AVG` over a document property run in process** — unless the input is known
  non-null. Two ways it can be: aggregate `_ts` or a non-nullable expression, or filter the nulls out
  in a way the planner can see. A `WHERE x IS NOT NULL` on a *promoted column* works; on a
  `JSON_VALUE` path the knowledge does not survive the projection, and the aggregate stays in
  process.
- **A `SUM` with no `GROUP BY` is sent beside a `COUNT(*)`.** Over no document the service's `SUM` is
  0 on the emulators, Azure's not measured, and SQL's is `NULL`, so the statement asks for both, and
  the sum reads `NULL` where the count is 0; an `AVG` over an integer, which is a `SUM` divided by a
  `COUNT`, takes the same sum. A group is never empty, so a grouped `SUM` is sent alone.
- **`MIN` and `MAX` are an order, and are asked as one.** The service skips a missing property as SQL
  skips a null, but counts a JSON `null`, compares values by JSON type first, and orders strings by
  code point where SQL orders them by UTF-16 code unit (Chapter 9.3). So `MIN` and `MAX` push where the
  schema says the property holds one type and never `null` — `"type": "integer"`, not
  `["integer", "null"]` — whether or not every document has it. A string's characters prove it outright
  where they are known: a `pattern` that rules them out (Chapter 14.4), an `enum` or `const`, a declared
  stored form, or a `WHERE` listing the values. `MAX(c."_ts")` always pushes, and so does
  `MAX(c."_etag")`, though `_etag` cannot be sorted at the service: an aggregate scans and needs no
  index.
- **Where nothing declares a string's characters, an ungrouped `MIN` or `MAX` pushes and is checked.**
  `MAX(c."id")` is the common case: an `id` may hold any character but `/` and `\`. An answer with nothing
  at or above U+D800 is Calcite's — every value on the far side of it in one order is on the far side in
  the other, across partitions too — and is used as it comes. Any other answer is replaced by reading the
  argument again in its order, `SELECT VALUE c.id … ORDER BY c.id DESC`, up to the first value below the
  line; or whole, where the path is not indexed. The same holds of `RETURNING BIGINT` over an integer
  nothing bounds, checked for a number past 2^53. Grouped, there is no one row to check, and it runs in
  process unless the characters are declared.
- **On the emulator, `MIN` and `MAX` over text that may hold U+0000 run in process**, grouped or not.
  The emulator stores U+0000 as U+FDD0 `0`, after every character from U+0001 to U+FDCF, and takes the
  extreme of what it stores: `MIN(c."id")` comes back as U+0001 where SQL's is U+0000, and across
  partitions the SDK picks the extreme of the per-partition answers by that order too, so no answer
  certifies itself. A schema that keeps U+0000 out (Chapter 9.3) keeps them pushed. Azure stores every
  string as written and is unaffected (Appendix E).

```sql
SELECT MIN(JSON_VALUE(c."DOC", '$.year' RETURNING INTEGER)) FROM "books" AS c
→ SELECT MIN(c.year) AS "EXPR$0" FROM books c        -- where the schema declares year an integer
```

Even then, the grouping and filtering around an in-process aggregate still push: the service applies
the `WHERE` and the planner reads only what it needs.

## 10.3 Groups and nulls

Cosmos keeps a document with no grouping property apart from one whose property is `null`, and omits
the key from the result for the former. SQL has one `NULL` group. The adapter normalises the key —
`IS_DEFINED(p) ? p : null` — so both land in SQL's single null group. The normalisation is skipped for
a key that is always present in the rows grouped: `id`, `_ts` and `_etag`, a property the schema
declares `required`, and one the statement's `WHERE` proves present —
`WHERE JSON_VALUE(c."DOC", '$.category') = 'bikes'` groups by `c.category` itself.

## 10.4 Grouping sets

`ROLLUP`, `CUBE` and `GROUPING SETS` group several ways at once, and Cosmos groups one way per
statement. Every grouping set is a coarsening of the finest one, so the adapter pushes the finest
grouping as a plain `GROUP BY` and rolls the partial results up in process:

```sql
SELECT JSON_VALUE(c."DOC", '$.category') AS "category", JSON_VALUE(c."DOC", '$.brand') AS "brand", COUNT(*)
FROM "products" AS c
GROUP BY ROLLUP (JSON_VALUE(c."DOC", '$.category'), JSON_VALUE(c."DOC", '$.brand'))
```

Over a container whose schema declares `category` and `brand` strings, being text keys (10.6), Cosmos
returns one row per category and brand; the per-category subtotals and the grand total are computed
from those. A partial `COUNT` is finished by summing; `SUM`, `MIN` and `MAX` finish as themselves;
`AVG` is decomposed into `SUM` and `COUNT` so it can be finished correctly.

## 10.5 `DISTINCT`

`SELECT DISTINCT` pushes as Cosmos `SELECT DISTINCT` over the selected paths, with the same null
normalisation as a grouping key, and under the same rule for a key read as text (10.6).
`COUNT(DISTINCT x)` becomes a grouping on `x` at the service — one row per distinct value crosses the
network — and the count is taken in process.

Unlike `GROUP BY`, `DISTINCT` *can* share a statement with an `ORDER BY`, so a distinct, sorted query
can be answered whole by the service — subject to the sorting rules of Chapter 9, and only where the
key is always present. A normalised key is no longer the property, so a sort on it runs in process
(Chapter 9.4).

Cosmos does not support continuation for `GROUP BY` and `DISTINCT` results, so such a statement is
always read to the end once started.

## 10.6 Grouping by text

`JSON_VALUE` reads a property as text (Chapter 7), and SQL groups what it reads: a stored number `30`
and a stored string `"30"` are both the text `'30'`, one group. Cosmos groups the value, and they are
two — pushed, `SELECT DISTINCT JSON_VALUE(c."DOC", '$.price')` returned `'30'` twice, a grouping
counted two groups of one, and `COUNT(DISTINCT …)` one too many. So a grouping key or a `DISTINCT`
column that is `JSON_VALUE` read as text groups at the service only where the container's schema
declares the path a string (`"type": "string"`, Chapter 14) — outright, or in the branch of the kind the
`WHERE` keeps — where there is no second type to keep apart, and otherwise groups in process. The
property is still extracted at the service, so the documents are not shipped whole:

```sql
SELECT JSON_VALUE(c."DOC", '$.status') AS "status", COUNT(*) AS "n"
FROM "orders" AS c GROUP BY JSON_VALUE(c."DOC", '$.status')
→ undeclared:  SELECT VALUE { "status": (IS_PRIMITIVE(c.status) ? c.status : null) } FROM orders c
               -- grouped and counted in process
  declared:    SELECT (IS_PRIMITIVE(c.status) ? c.status : null) AS "status", COUNT(1) AS "n"
               FROM orders c GROUP BY (IS_PRIMITIVE(c.status) ? c.status : null)
```

A key read as its declared type is the value rather than its text, and groups at the service either
way: a promoted column, `id`, `_ts`, or a `JSON_VALUE` with `RETURNING` a number or a boolean — grouped
by its type's test, `IS_NUMBER(p) ? p : null`, so a document holding an object or an array there lands
in the null group, as it does in SQL. `RETURNING DECIMAL` is not the value: it parses `"2"` and
`" 2 "` to one number the service holds as two strings, so a grouping by it is Calcite's (Chapter 7).

---

[← Previous: Sorting and paging](09-sorting-and-paging.md) · [Contents](README.md) · [Next: Arrays →](11-arrays.md)
