# 11. Arrays

Cosmos documents often hold arrays — tags, line items, addresses. Cosmos SQL reaches into them with
`JOIN alias IN path`, which iterates a document's own array (it is not a relational join). The adapter
maps SQL's `UNNEST` onto it, and the SQL array functions onto Cosmos's.

## 11.1 Reading an array as a column

```sql
SELECT c."id", JSON_QUERY(c."DOC", '$.tags' RETURNING VARCHAR ARRAY) AS "tags"
FROM "products" AS c
→ SELECT VALUE { "id": c.id, "tags": (IS_ARRAY(c.tags) ? c.tags : null) } FROM products c
```

The column is a SQL array of the element type, and arrives in .NET as an array — `string?[]` for
`VARCHAR ARRAY`, `int?[]` for `INTEGER ARRAY`. Elements are read as the declared type: a `VARCHAR
ARRAY` over `[1, 2]` fails with *Expected a JSON string*, rather than handing back numbers. Element
nullability always follows SQL's rule that array elements are nullable; there is no syntax to say
otherwise.

A document with no array at the path — absent, null or a scalar — gives a null column. So does one
with an object there, where Calcite fails, as it does under the null test of such a column, its
`CARDINALITY` and an `UNNEST` of it, each of which answers (Chapter 23).

**Use `JSON_QUERY`, not `JSON_VALUE`, for arrays.** `JSON_VALUE` extracts scalars only; with an array
`RETURNING` it is null for every document in Calcite, and the adapter answers the same way rather than
inventing another meaning.

## 11.2 `UNNEST`: one row per element

```sql
SELECT c."id"
FROM "products" AS c,
     UNNEST(JSON_QUERY(c."DOC", '$.tags' RETURNING VARCHAR ARRAY)) AS t("tag")
WHERE t."tag" = 'steel'
→ SELECT VALUE { "id": c.id } FROM products c JOIN t0 IN c.tags WHERE (t0 = @p0)
```

The traversal and a predicate over the element are both evaluated by the service. A predicate over
the element is written as a `WHERE` after the `JOIN`, which is exactly traverse-then-filter. When the
element itself is selected, it is added to the object the statement returns.

Over an array read `RETURNING ANY ARRAY` or `RETURNING VARIANT ARRAY`, a comparison, arithmetic, a
function or a cast of the element is written into the request as it stands, and may answer otherwise
than Calcite: the service compares an `ANY` element with a decimal in doubles where Calcite compares
it exactly, its arithmetic reads no number in numeric text where Calcite's does, a `VARIANT` element
equals a text Calcite holds it unequal to, and over an element of a kind Calcite fails on, a string
ordered against a number among them, the statement answers (Chapter 23). A null test of the element
answers as Calcite's does.

`JSON_VALUE` or `JSON_QUERY` over the element reads a string as a document, as Calcite does, and is
computed in process, as is a type test such as `IS_DEFINED` over it; over an element that is no string,
an object among them, the statement fails where Calcite fails. Over an array read `RETURNING VARIANT
ARRAY`, such a call or test in a condition fails even over a string, where Calcite answers: the adapter
holds the element in a `VARIANT` box where Calcite holds its text. Selected, it answers; in a condition,
read the array `RETURNING ANY ARRAY`.

In a planner you build (Chapter 21), the plan may evaluate a traversal in process rather than send
it to the service. There, a `WHERE` that reads the element and the document together is moved
beside the traversal, as Calcite's own rule moves it, and its conditions on the document are sent,
only where nothing the move would newly leave above the traversal can fail on a document the schema
admits. The adapter reads the element of a `VARCHAR ARRAY` traversed as above, without `WITH
ORDINALITY`: comparing it with a text constant, a `LIKE` over it and a null test of it never fail,
so this `WHERE` sends its condition on the document with a schema or without one:

```sql
WHERE JSON_VALUE(c."DOC", '$.kind') = 'A' AND (JSON_VALUE(c."DOC", '$.kind') = 'B' OR t."tag" = '1')
→ WHERE (c.kind = @p0)   -- the rest in process
```

Otherwise the whole `WHERE` stays above the traversal, and none of its conditions on the document
is sent. Among what keeps it there, where the move would newly leave it above the traversal: a cast
of the element, whatever the schema says of the array's items; any reading of an element of another
array type, of one traversed `WITH ORDINALITY`, or of `StringToArray`; and a cast or a `RETURNING`
of a property that can fail on a value the schema admits. Declaring a property's values can let such
a cast go: with `n` declared an integer from 0 to 100, `JSON_VALUE(c."DOC", '$.n' RETURNING INTEGER)`
cannot fail (Chapter 14.2).

Where the plan evaluates the traversal in process, a condition on the document the move takes
beside it is evaluated on every document the request returns, those whose array yields no element
among them, as Calcite's own rule evaluates it, and can fail there (Chapter 23).

Write the array as `JSON_QUERY(… RETURNING … ARRAY)`, which Calcite can evaluate in process too.
`StringToArray(JSON_QUERY(…))` names the same path and is pushed in a planner you build (Chapter 21),
and through a connection the statement fails. `StringToArray` over `JSON_VALUE` is not the array at the
path: `JSON_VALUE` is null over an array, so the call is the service's function, which parses a string
the path holds (11.4), and an `UNNEST` of it fails, whatever the container declares (Chapter 23). Nor is
`StringToArray` over a `JSON_QUERY` that returns an array, which is the array itself rather than its
text: the function is undefined over it, and an `UNNEST` of it fails.

Limits on what can share the statement:

- **A sort on the element runs in process.** Azure rejects `ORDER BY t0` (the emulator accepts it).
- **A row limit or grouping above the traversal** runs in process — the traversal multiplies rows, so
  it has to come first, and Cosmos evaluates `OFFSET`/`LIMIT` and `GROUP BY` against the multiplied
  rows only in that order.
- **`DISTINCT` above a traversal** runs in process.

To ask only whether *some* element matches, filter on the array instead of unnesting it (11.4);
unnesting then de-duplicating is a heavier way to ask the same question.

## 11.3 Subscripts

A JSON path subscript counts from **zero**, as SQL/JSON paths do and as Cosmos does, and is passed
through:

```sql
JSON_VALUE(c."DOC", '$.tags[0]')   →   (IS_PRIMITIVE(c.tags[0]) ? c.tags[0] : null)
```

A SQL array subscript, which counts from **one**, over a typed array is computed in process, since
Calcite converts the element to the array's element type, a stored 5 to '5' for a `VARCHAR ARRAY`, which
need not be what the path holds: nothing of `(JSON_QUERY(c."DOC", '$.tags' RETURNING VARCHAR ARRAY))[1]`
is sent, and Calcite takes it over the document or over the array read as a column, whose elements
are read as 11.1 says. Compare an element at the service through its JSON path. `ARRAY_SLICE`, which
counts from zero in Calcite as at the service, is computed in process too: where the window does not lie
within the array, Calcite answers an empty array and the service the part of the window that does.

BigQuery's subscripts, `a[OFFSET(n)]`, `a[ORDINAL(n)]`, `a[SAFE_OFFSET(n)]` and `a[SAFE_ORDINAL(n)]`,
are computed in process wherever they appear. Each fails the statement where the service's path
would read nothing: all four over a value that is not an array, `OFFSET` and `ORDINAL` past either
end, and `SAFE_OFFSET`, despite its name, at the array's length and one past it.

An element holds whatever the document put there, and no declaration says otherwise: a schema states
what a property holds, and none reaches an element. So a comparison of one read as text is decided as
one over a property nothing declares — `5` renders as `'5'`, which is below `'m'` in SQL and no string
at all to Cosmos (Chapter 8.3). An equality with text no other value renders as is sent exactly, and so
is an ordering whose answer the other kinds' renderings settle: every number's text sorts below `'BIKES'`
and `'true'` and `'false'` above it, so `> 'BIKES'` is the string's comparison or a boolean. Any other
ordering sends a weakening, as one over a property does: the string's comparison beside a test of the
element's kind, which keeps every number and boolean, and the ordering is rechecked in process. Calcite
answers a test of an element as it answers one of a property holding the same value, and as one of a
missing property where the array is shorter or is no array at all, so the test is read as a property's:

```sql
WHERE JSON_VALUE(c."DOC", '$.tags[0]') = 'x'
→ WHERE (c.tags[0] = @p0)

WHERE JSON_VALUE(c."DOC", '$.tags[0]') > 'BIKES'
→ WHERE ((c.tags[0] > @p0) OR IS_BOOL(c.tags[0]))

WHERE JSON_VALUE(c."DOC", '$.tags[0]') < 'm'
→ WHERE (IS_DEFINED(c.tags[0]) AND ((c.tags[0] < @p0) OR NOT IS_STRING(c.tags[0])))   -- then rechecked
```

## 11.4 Array functions

| SQL | Cosmos |
| --- | --- |
| `CARDINALITY(a)` | `ARRAY_LENGTH(a)` |
| `x MEMBER OF a` | `ARRAY_CONTAINS(a, x)` |
| `ARRAY_CONCAT(a, b, …)` | `ARRAY_CONCAT(a, b, …)` |
| `ARRAY_INTERSECT(a, b)` | `SETINTERSECT(a, b)` |
| `ARRAY_UNION(a, b)` | `SETUNION(a, b)` |
| `StringToArray(s)` | `StringToArray(s)` — parses JSON text; not Postgres's `STRING_TO_ARRAY`. Over `JSON_VALUE` read as text, only where the container declares the path a string; otherwise the statement fails, since Calcite has no body for it. Over a `RETURNING` of another type, wherever that accessor is sent; the function is undefined over a number or a boolean |

```sql
SELECT c."id" FROM "products" AS c
WHERE 'steel' MEMBER OF JSON_QUERY(c."DOC", '$.tags' RETURNING VARCHAR MULTISET)
  AND CARDINALITY(JSON_QUERY(c."DOC", '$.tags' RETURNING VARCHAR ARRAY)) > 1
→ WHERE (ARRAY_CONTAINS(c.tags, @p0) AND (ARRAY_LENGTH(c.tags) > @p1))
```

`CARDINALITY` of a `MAP` has no Cosmos counterpart and runs in process. `ARRAY_CONCAT`,
`ARRAY_INTERSECT` and `ARRAY_UNION` push between two paths but not against an **array literal** —
`ARRAY['x', 'y']` does not render yet, so a comparison with a constant set stays in process.

## 11.5 An empty array constant

`JSON_QUERY('[]', '$' RETURNING VARCHAR ARRAY)` — an accessor over a literal — is a constant, computed
once and sent as a parameter, so an expression like
`COALESCE(JSON_QUERY(c."DOC", '$.tags' RETURNING VARCHAR ARRAY), JSON_QUERY('[]', '$' RETURNING VARCHAR ARRAY))`
still pushes.

---

[← Previous: Aggregation](10-aggregation.md) · [Contents](README.md) · [Next: Joins →](12-joins.md)
