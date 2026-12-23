# 18. Geography

Cosmos stores shapes as GeoJSON and evaluates spatial functions **geodesically**: coordinates are
WGS84 longitude and latitude, and distances are in metres. Calcite's own `ST_*` functions are
**planar** — JTS geometry over an unprojected coordinate system, answering in the units of that
system, here degrees. The two are different questions with the same spelling, and not off by a
factor: one degree of longitude is 111 km at the equator and 19 km at 80° north, and two candidates
can swap order between the two models.

The geodesic reading comes from the `Apache.Calcite.Geography` package, which the adapter depends on.
Its operators are named `CLR_ST_GEOG_*`.

## 18.1 There is no `GEOGRAPHY` type

A geography and a geometry are the same SQL type (`GEOMETRY`), carried by the same class. **The
operator's name is the whole of what says which reading is meant**: `CLR_ST_GEOG_DISTANCE` is geodesic
metres, `ST_DISTANCE` is planar degrees. Calcite's type system has no room for a type of the package's
own that a schema could register, so the type gave way to the registration.

The cost is that a mixed expression is not refused: `CLR_ST_GEOG_DISTANCE(ST_BUFFER(g, 0.1), h)`
buffers by 0.1 *degrees* and then measures in *metres*, and both halves run. Use the `CLR_ST_GEOG_*`
family consistently.

## 18.2 Making the names available

On a connection, register the geography functions on the root schema — through the data source
builder, since a connection's root is read-only:

```csharp
var dataSource = new CalciteDataSourceBuilder(connectionString)
    .ConfigureRootSchema(root => Apache.Calcite.Geography.Schema.GeographySchema.AddTo(root))
    .Build();
```

A host that assembles its own planner chains the operator table instead:

```csharp
SqlOperatorTables.chain(SqlStdOperatorTable.instance(), GeographyOperatorTable.Instance())
```

## 18.3 Reading a stored shape

No column is typed as a geometry. A shape stored in a document reaches an operator by being parsed
from its GeoJSON:

```sql
SELECT c."id"
FROM "products" AS c
WHERE CLR_ST_GEOG_DWITHIN(
        CLR_ST_GEOG_GEOMFROMGEOJSON(JSON_QUERY(c."DOC", '$.location')),
        CLR_ST_GEOG_GEOMFROMGEOJSON('{"type":"Point","coordinates":[-122.3,47.6]}'),
        1000)
→ WHERE (ST_DISTANCE(c.location, {"type":"Point","coordinates":[-122.3,47.6]}) <= 1000)
```

That pushes, and nothing is parsed: `JSON_QUERY` over `DOC` is a document path, so the constructor
collapses onto it and the statement names the property — the service reads it as the shape. A
constructor over a literal is written into the statement as the GeoJSON object. A constructor over a
*computed* string is declined and evaluated in process.

## 18.4 What pushes

| written | sent as |
| --- | --- |
| `CLR_ST_GEOG_DISTANCE(a, b)` | `ST_DISTANCE(a, b)` |
| `CLR_ST_GEOG_WITHIN(a, b)` | `ST_WITHIN(a, b)` |
| `CLR_ST_GEOG_INTERSECTS(a, b)` | `ST_INTERSECTS(a, b)` |
| `CLR_ST_GEOG_ISVALID(a)` | `(IS_OBJECT(a) ? ST_ISVALID(a) : null)` — null where no object is stored |
| `CLR_ST_GEOG_DWITHIN(a, b, d)` | `(ST_DISTANCE(a, b) <= d)` — inclusive, measured to match the service's own comparison |
| `CLR_ST_GEOG_GEOMETRYTYPE(<stored shape>)` | `UPPER(c.location.type)` — GeoJSON records the type as a member, `Point` where SQL's is `POINT` |
| `CLR_ST_GEOG_ASGEOJSON(<stored shape>)` in a select list | the property itself, read as JSON text |
| `CLR_ST_GEOG_GEOMFROMGEOJSON(JSON_QUERY(…))` in a select list | the property, read back into a geometry |

Everything else in the package is evaluated in process. `CLR_ST_GEOG_X` and `CLR_ST_GEOG_Y` are not
pushed: they would be `coordinates[0]` and `[1]` only for a point, and over a polygon the service would
return a ring where the in-process function raises.

Selecting a shape returns a geometry with SRID 4326, built by the package's own GeoJSON reader, so a
pushed column and an in-process one are the same value.

## 18.5 Ordering by distance

```sql
SELECT c."id",
       CLR_ST_GEOG_DISTANCE(CLR_ST_GEOG_GEOMFROMGEOJSON(JSON_QUERY(c."DOC", '$.location')),
                            CLR_ST_GEOG_GEOMFROMGEOJSON('{"type":"Point","coordinates":[-122.3,47.6]}')) AS "metres"
FROM "products" AS c
ORDER BY 2
FETCH FIRST 10 ROWS ONLY
→ … ORDER BY ST_DISTANCE(c.location, {"type":"Point",…}) ASC OFFSET 0 LIMIT 10
```

The distance is written into the statement twice, once selected and once ordered, because Cosmos
cannot order by a projection alias. Through a connection the constant point is evaluated while the query
is planned and arrives bound as a parameter, `ST_DISTANCE(c.location, @p0)`, rather than written inline;
it is the same GeoJSON object either way, and a filter on the distance pushes the same way. (This sort is covered by the adapter's own planning tests; the
exact plan shape a `CalciteConnection` presents for it has not yet been separately verified — check
`EXPLAIN PLAN FOR` if a distance-ordered page is slow.)

Cosmos normally refuses an `ORDER BY` on anything but a path; a geodesic distance is the measured
exception. The distance must be the **only** sort key — a second key beside it is rejected by the
service. A distance is nullable (a document may have no location), so this needs
`DefaultNullCollation = "LOW"` (Chapter 9) — unless the container's schema (Chapter 14) says every
document holds a point the service will measure: the location required by its parent, and its subschema
an object whose `type` is pinned to `Point`, with both members required and both ordinates bounded.

```json
{ "type": "object",
  "required": ["location"],
  "properties": { "location": { "type": "object", "required": ["type", "coordinates"],
    "properties": {
      "type": { "const": "Point" },
      "coordinates": { "type": "array", "minItems": 2, "maxItems": 3,
        "prefixItems": [ { "type": "number", "minimum": -180, "maximum": 180 },
                         { "type": "number", "minimum": -90, "maximum": 90 } ] } } } } }
```

Without the outer `required` the schema says what a location is where a document has one, and a document
without one conforms; its distance still sorts first at the service, so under the default placement the
sort runs in process.

A geometry itself is not an orderable value; ordering by a shape runs in process.

## 18.6 Parameters

A parameter whose value is a geometry is bound as the GeoJSON object it represents, exactly as a
literal shape is written into the statement — so a parameterised proximity query behaves like a
literal one, and pushes like one:

```sql
WHERE CLR_ST_GEOG_DISTANCE(p."Location", CAST(? AS GEOMETRY)) < 50000.0      -- the filter
ORDER BY CLR_ST_GEOG_DISTANCE(p."Location", CAST(? AS GEOMETRY))            -- the sort
```

become `ST_DISTANCE(c.location, @p0) < @p1` and `ORDER BY ST_DISTANCE(c.location, @p0)`. Bind a
geometry (a NetTopologySuite `Point`, say) or WKT text, which the driver parses into one; GeoJSON
*text* is not accepted for a `GEOMETRY` parameter and fails before the query runs. (A *string* parameter passed to `CLR_ST_GEOG_GEOMFROMGEOJSON` is a computed constructor
and is evaluated in process; pass the geometry, or write the GeoJSON as a literal.)

## 18.7 Containers that read coordinates as a plane

What `ST_DISTANCE` means at the service is decided by the container's `geospatialConfig`, not by the
name in the query: over a container configured as `Geometry`, the service answers the planar question,
in the units of the coordinate system, and says nothing about having done so. Measured, the same
statement over the same two points:

| container | `ST_DISTANCE(c.location, <point>)` |
| --- | --- |
| `Geography` | `1342.14…` — metres |
| `Geometry` | `0.01414…` — degrees |

So **a `CLR_ST_GEOG_*` call over a container configured as `Geometry` is refused while planning**,
rather than sent to return a number in the wrong units.

## 18.8 A pushed spatial predicate is not rechecked

Spatial predicates push exactly or not at all; a weakened version with an in-process recheck is not
used.

The service and the package measure distances and draw edges the same way: both measure distances on
the WGS84 ellipsoid, and both draw the edge between two vertices as a great-circle arc. Measured side
by side, their distances between two points agree to eight significant digits or better, and from a
point to a line to seven, about a centimetre apart 1,100 km off a line; to a polygon whose ring the
two read as the same region (18.9), the widest gap measured was 4.75 m, from a point 1,850 km outside
it. In every case measured, the two put a polygon's edge in the same place to within a micrometre. Of
these, only the distances between two points were also measured against an account; the rest, here and
below, was measured on the emulator.

That is close, not identical, and a recheck would act on the difference: it would discard a row the
service kept whose distance sits within that margin of the threshold. For the same reason, a query
whose spatial predicate does *not* push — say, over a shape computed from a document's values — can
disagree with a pushed version of the same query for a point that close to a boundary. Over a polygon
whose ring the two read as different regions, it can disagree far from any boundary too (18.9).

`CLR_ST_GEOG_ISVALID` differs from the service on two of the twelve shapes measured. The service calls
a line between two antipodal points invalid, where the package calls most such lines valid
([calcite-dotnet#200](https://github.com/ikvmnet/calcite-dotnet/issues/200)); and the service calls a
polygon whose ring is not closed invalid, where the package cannot read its GeoJSON at all, so a query
that reads the shape in process fails. Over a stored shape the call is pushed, so there the query gets
the service's answer; but a query that also selects a stored ring that is not closed as a geometry
still fails, the column being read back through the package's reader.

## 18.9 Write each outer ring counter-clockwise

The service and the package do not read a polygon's ring the same way. The service reads it by its
winding: the region on the ring's left is inside, so a ring wound counter-clockwise encloses the
region it goes around. The package reads every ring as the smaller of the two regions it divides the
earth into, whichever way it is wound. For a polygon of one ring, the two agree only when it is wound
counter-clockwise around less than half the earth. How the two read a polygon with a hole was not
measured.

Measured on the emulator, over a box from 10°W to 10°E and 20°N to 40°N, and a ring through three
points on 10°S, each wound both ways:

| ring | pushed, the service reads | in process, the package reads |
| --- | --- | --- |
| the box, counter-clockwise | the box | the box |
| the box, clockwise | everything outside the box | the box |
| 10°S, the northern side on its left | the northern region | the southern cap |
| 10°S, the southern side on its left | the southern cap | the southern cap |

So where a polygon's one ring has more than half the earth on its left — wound clockwise around a
smaller region, or counter-clockwise around a larger one — the polygon is one region when the
predicate is pushed and the other when it runs in process, and every point off the ring answers
`CLR_ST_GEOG_WITHIN` and `CLR_ST_GEOG_INTERSECTS` the other way, not only points near an edge. Over
six stored points, one of them inside the box, this query returns the five points outside the box
when it is pushed, and only the one inside when it is evaluated in process (measured with the
adapter's pushdown rules turned off):

```sql
SELECT c."id"
FROM "winding" AS c
WHERE CLR_ST_GEOG_WITHIN(
        CLR_ST_GEOG_GEOMFROMGEOJSON(JSON_QUERY(c."DOC", '$.point')),
        CLR_ST_GEOG_GEOMFROMGEOJSON('{"type":"Polygon","coordinates":[[[-10,20],[-10,40],[10,40],[10,20],[-10,20]]]}'))
```

Distances split the same way: from `POINT(0 30)`, inside the box, to the box wound clockwise, the
service measures 963,627 m and the package 0.

Nothing warns of it. Both sides call all four rings valid, and the adapter sends a ring in the order it
was written, whether written into the statement or bound as a parameter. So wherever the call pushes,
the predicate gets the service's reading. Wherever it runs in process, it gets the package's: over a
shape computed from a document's values, over GeoJSON text passed through a string parameter (18.6),
or wherever the rest of the query keeps it there (Chapter 8.1). This is an exception to the rule of
Chapter 1.3 that a query gives the same answer pushed and in process, and to Chapter 1.4's that a
statement the service would answer differently is never sent.

**Write each outer ring counter-clockwise and around less than half the earth.** Counter-clockwise is
what GeoJSON's right-hand rule and Cosmos ask; less than half the earth is the only size the package
reads as written. Written so, both read a polygon of one ring as the region you mean. A ring around
more than half the earth has no form both read alike: the package reads it as the smaller region
however it is wound.

## 18.10 Not offered

`ST_ISVALIDDETAILED` (Cosmos-specific, returns a document), the service's `ST_AREA` (the package's
`CLR_ST_GEOG_AREA` runs in process instead, and does not give the service's figures), and sorting by
anything spatial other than a distance.

---

[← Previous: Full text and vector search](17-full-text-and-vector-search.md) · [Contents](README.md) · [Next: Performance and cost →](19-performance.md)
