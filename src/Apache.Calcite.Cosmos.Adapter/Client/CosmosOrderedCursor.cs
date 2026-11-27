using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Sql;
using Apache.Calcite.Cosmos.Facts;
using Apache.Calcite.Cosmos.Facts.Saturation;
using Apache.Calcite.Extensions.Runtime;

namespace Apache.Calcite.Cosmos.Adapter.Client
{

    /// <summary>
    /// Reads a statement whose order, or whose rows, the plan proved only around values the rows will hold: checks them
    /// as they arrive, keeps the service's answer where they certify it, and reads the fallback statement where they do
    /// not — the run-time half of an anchored verdict (<see cref="CosmosOrderProgram"/>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The certificate.</b> An anchor (<see cref="CosmosServiceOrder.IsAnchor"/>) has its place in the stream the
    /// service returns: every row before it is at most it in Calcite's order, and every row after at least, through one
    /// partition's order and through the SDK's merge of several alike. So:
    /// </para>
    /// <list type="bullet">
    /// <item><description><b>A stream</b> is in Calcite's order once every run of rows between two anchors is re-sorted:
    /// each anchor is emitted as it arrives, after the run before it, sorted. A <c>DISTINCT</c>'s repeats, which the
    /// SDK's merge can leave apart across partitions where the orders part, fall in one tie class of the sorted stream,
    /// and are dropped there.</description></item>
    /// <item><description><b>A window</b> <c>OFFSET o LIMIT f</c> holds the rows Calcite's does where its last row is an
    /// anchor, or the stream ended inside it, and its first is one where <c>o &gt; 0</c>: every row skipped is at most
    /// the first and every row past it at least the last. Re-sorted, it is allowable. Otherwise the statement is read
    /// again unpaged and the page taken here, from the sorted stream, stopping once the page is out and the run it ended
    /// in is closed. A <c>DISTINCT</c>'s window with an offset is never certified, a repeat before it counting twice
    /// where it cannot be seen, and is read unpaged from the start.</description></item>
    /// <item><description><b>An extreme</b> that is an anchor is Calcite's; any other is replaced by the extreme of its
    /// argument read again, in its order up to the first anchor where the service orders it, and whole
    /// otherwise.</description></item>
    /// <item><description><b>A comparison with a parameter</b> is exact where the value is an anchor: the string bound,
    /// read as it is and never through a serialisation of it, holds none of the bands the comparison leaves out
    /// (<see cref="CosmosOrderComparison.Outside"/>). Otherwise the statement is read unpaged with the comparison weakened
    /// to a bound every string Calcite keeps satisfies, and the rows the conjunct it sits in drops are dropped here
    /// (<see cref="CosmosRecheck"/>), compared with the string bound by UTF-16 unit as Calcite compares it, before any
    /// order is checked — what is left of a stream is a stream the certificate holds of.</description></item>
    /// <item><description><b>A conjunct a value no target can be sent would fail</b> (<see cref="CosmosSlotFallback"/>)
    /// is sent as <c>true</c>, replaced before any comparison inside it is weakened, so that one swapped first never
    /// leaves its text unmatched. Where the plan admitted it, the statement read is the fallback the plan wrote
    /// (<see cref="CosmosQuery.Fallback"/>), unpaged, and the conjunct is rechecked here whole, as a weakened
    /// comparison's is; a pushed weakening is rechecked by Calcite's own filter above, and its statement is the one
    /// written.</description></item>
    /// </list>
    /// <para>
    /// <b>One iterator per statement, read from its start.</b> Each statement is opened through the executor once and read
    /// to where the program stops; the fallback is a statement of its own. Resuming a cross-partition order from a
    /// continuation token in a new iterator lost and repeated rows on the probe account, which no check of the rows that
    /// arrived can see, so nothing here resumes anything.
    /// </para>
    /// <para>
    /// <b>What it reports.</b> An activity, <c>cosmos.order</c>, around the statements it sends, tagged with the program
    /// (<c>cosmos.order.program</c>: <c>sort</c>, <c>page</c>, <c>extreme</c>, <c>comparison</c> or <c>fallback</c>),
    /// whether the fallback was read (<c>cosmos.order.reissued</c>), and how many rows were held back because they were
    /// no anchors and re-sorted (<c>cosmos.order.buffered</c>).
    /// </para>
    /// </remarks>
    /// <typeparam name="TRow">The plan's row type.</typeparam>
    sealed class CosmosOrderedCursor<TRow> : ClrCursor<TRow>
    {

        /// <summary>
        /// Opens a statement under its program: binds which comparisons the parameters decide, sends the statement the
        /// program reads first, and waits for its first page.
        /// </summary>
        /// <param name="executor">Executes each statement the program sends.</param>
        /// <param name="query">The statement, its parameters bound.</param>
        /// <param name="program">What completes it.</param>
        /// <param name="rowBuilder">Builds one row from the JSON value Cosmos returned for it.</param>
        /// <param name="cancellationToken">The token the open runs under.</param>
        /// <returns>The rows.</returns>
        public static async ValueTask<IClrCursor<TRow>> OpenAsync(ICosmosQueryExecutor executor, CosmosQuery query, CosmosOrderProgram program, Func<JsonElement, TRow> rowBuilder, CancellationToken cancellationToken)
        {
            var cursor = new CosmosOrderedCursor<TRow>(executor, query, program, rowBuilder);

            try
            {
                await cursor.StartAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                cursor.Dispose();
                throw;
            }

            return cursor;
        }

        /// <summary>
        /// How the rows of the statement being read become the cursor's.
        /// </summary>
        enum Mode
        {
            /// <summary>As they come, but for a recheck and a page taken here.</summary>
            Pass,

            /// <summary>Anchors at once, the runs between them sorted.</summary>
            Stream,

            /// <summary>The page the service took, certified by its edges or read again.</summary>
            Window,

            /// <summary>The aggregate's row, each extreme certified or read again.</summary>
            Extreme,
        }

        readonly ICosmosQueryExecutor _executor;
        readonly CosmosQuery _query;
        readonly CosmosOrderProgram _program;
        readonly Func<JsonElement, TRow> _rowBuilder;
        readonly CosmosKeyComparer _comparer;
        readonly Activity? _activity;
        readonly Dictionary<string, object?> _values = new(StringComparer.Ordinal);
        readonly IReadOnlyList<CosmosSlotFallback> _unsendable;
        readonly List<CosmosOrderComparison> _weakened = new();
        readonly List<(CosmosRecheck Conjunct, IReadOnlyList<(CosmosOrderComparison Comparison, string? Value)> Comparisons)> _checks = new();
        readonly List<JsonElement> _run = new();
        readonly Queue<JsonElement> _ready = new();
        readonly HashSet<string> _tied = new(StringComparer.Ordinal);

        readonly long _offset;
        readonly long? _fetch;

        IClrCursor<JsonElement>? _source;
        Mode _mode;
        long _skip;
        long? _take;
        long _skipped;
        long _taken;
        bool _exhausted;
        bool _finished;
        bool _fallback;
        JsonElement? _tie;
        int _buffered;
        TRow _current = default!;

        CosmosOrderedCursor(ICosmosQueryExecutor executor, CosmosQuery query, CosmosOrderProgram program, Func<JsonElement, TRow> rowBuilder)
        {
            _executor = executor ?? throw new ArgumentNullException(nameof(executor));
            _query = query;
            _program = program ?? throw new ArgumentNullException(nameof(program));
            _rowBuilder = rowBuilder ?? throw new ArgumentNullException(nameof(rowBuilder));
            _comparer = new CosmosKeyComparer(program.Keys);

            foreach (var parameter in query.Parameters)
                _values[parameter.Name] = parameter.Value;

            _unsendable = CosmosQueries.Unsendable(query);

            _offset = Limit(program.Offset) ?? 0;
            _fetch = Limit(program.Fetch);

            _activity = CosmosInstrumentation.ActivitySource.StartActivity("cosmos.order");
            _activity?.SetTag("db.query.text", query.Sql);
            _activity?.SetTag("cosmos.order.program", program.Name);
            _activity?.SetTag("cosmos.order.reissued", false);
            _activity?.SetTag("cosmos.order.buffered", 0);
        }

        /// <inheritdoc />
        public override TRow Current => _current;

        /// <summary>
        /// Reads a row limit's count, written or bound.
        /// </summary>
        long? Limit(CosmosRowLimit? limit)
        {
            if (limit is not CosmosRowLimit l)
                return null;

            if (l.Count is int count)
                return count;

            return l.Parameter is string name && _values.TryGetValue(name, out var value) && value is not null
                ? Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture)
                : null;
        }

        /// <summary>
        /// Decides which statement is read first, and opens it.
        /// </summary>
        async ValueTask StartAsync(CancellationToken cancellationToken)
        {
            // A comparison is decided on the value Calcite compares, the string bound: exact where it holds none of the
            // bands the comparison leaves out, and otherwise weakened in the fallback, every conjunct holding one rechecked
            // here, against the values. A null is no string, and is sent exact, where the guard beside it makes it false.
            var compared = new List<(CosmosOrderComparison Comparison, string? Value)>(_program.Comparisons.Count);
            foreach (var comparison in _program.Comparisons)
            {
                var value = Compared(comparison.Parameter);
                compared.Add((comparison, value));

                if (value is not null && (JsonValues.MaskOf(value) & comparison.Outside) != JsonCharacterBand.None)
                    _weakened.Add(comparison);
            }

            if (_weakened.Count > 0)
                foreach (var conjunct in _program.Rechecks)
                    _checks.Add((conjunct, compared));

            // A conjunct naming a value no target can be sent is sent as true; one the plan admitted is read in the
            // fallback the plan wrote, and rechecked here whole, against the values.
            foreach (var entry in _unsendable)
                if (entry.Recheck is CosmosRecheck recheck)
                {
                    _fallback = true;
                    _checks.Add((recheck, entry.Comparisons.Select(c => (c, Compared(c.Parameter))).ToList()));
                }

            var sql = CosmosQueries.Replaced(_query.Sql, _unsendable);

            if (_program.Extremes.Count > 0)
            {
                _mode = Mode.Extreme;
                _source = await OpenAsync(sql, _query.MaxItemCount, cancellationToken).ConfigureAwait(false);
                return;
            }

            if (_weakened.Count > 0 || _fallback)
            {
                await ReissueAsync(cancellationToken).ConfigureAwait(false);
                return;
            }

            if (_program.Keys.Count == 0)
            {
                _mode = Mode.Pass;
                _source = await OpenAsync(sql, _query.MaxItemCount, cancellationToken).ConfigureAwait(false);
                return;
            }

            if (_offset == 0 && _fetch is null)
            {
                _mode = Mode.Stream;
                _source = await OpenAsync(sql, _query.MaxItemCount, cancellationToken).ConfigureAwait(false);
                return;
            }

            // A DISTINCT's offset counts what the service returned, which across partitions may hold a value twice
            // where the orders part, and a repeat before the window cannot be seen: no window of one is certified.
            if (_program.Distinct && _offset > 0)
            {
                await ReissueAsync(cancellationToken).ConfigureAwait(false);
                return;
            }

            _mode = Mode.Window;
            _source = await OpenAsync(sql, _query.MaxItemCount, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Returns the value a comparison with a parameter is made against, as Calcite compares it: the string bound, read
        /// as written where the statement sends it in its target's stored spelling; <c>null</c> for anything else, which
        /// no string compares with.
        /// </summary>
        string? Compared(string name) =>
            _values.TryGetValue(name, out var bound) && bound is string text
                ? CosmosQueries.IsStored(_query, name) ? EmulatorStoredText.WrittenOf(text) : RenderingPrinterFaults.Has(RenderingPrinterFault.M40) ? Serialised(text) : text
                : null;

        /// <summary>M40's value: the string as System.Text.Json writes it, a lone surrogate as U+FFFD, which no reader compares with.</summary>
        static string Serialised(string text) => JsonSerializer.SerializeToElement(text).GetString()!;

        /// <summary>
        /// Reads the fallback in place of what was read: the statement unpaged, each conjunct a value no target can be sent
        /// would fail sent as <c>true</c>, each comparison whose parameter is no anchor weakened, the page taken here.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The weakened form takes the place of the text written for the exact one, which occurs once: it names the
        /// parameter slot <see cref="CosmosOrderComparison.Parameter"/>, which the parameter list hands out to that
        /// comparison alone. Which comparisons are weakened is the value's to decide, so the fallback is finished here
        /// rather than when the statement is built, and its two forms per comparison would otherwise be as many statements
        /// as there are combinations of them.
        /// </para>
        /// <para>
        /// A conjunct sent as <c>true</c> is replaced first, and a comparison inside it is not swapped: its text went with
        /// the conjunct's, and swapped first it would have left the conjunct's text unmatched, its other leaves naming a
        /// slot that cannot be sent. Where an entry the plan admitted applies, the statement is the fallback the plan wrote,
        /// which selects the members its recheck reads beside the program's.
        /// </para>
        /// </remarks>
        async ValueTask ReissueAsync(CancellationToken cancellationToken)
        {
            _source?.Dispose();
            _source = null;

            var sql = CosmosQueries.Replaced(_fallback ? _query.Fallback!.Unpaged : _program.Unpaged, _unsendable);
            foreach (var comparison in _weakened)
                if (_unsendable.Any(e => e.Text.Contains(comparison.Exact, StringComparison.Ordinal)) == false)
                    sql = sql.Replace(comparison.Exact, _values.TryGetValue(comparison.Bound, out var bound) && bound is not null ? comparison.Weakened : comparison.Guarded, StringComparison.Ordinal);

            _mode = _program.Keys.Count > 0 ? Mode.Stream : Mode.Pass;
            _skip = _offset;
            _take = _fetch;
            _activity?.SetTag("cosmos.order.reissued", true);

            var size = _fetch is long fetch && _offset + fetch is > 0 and <= int.MaxValue ? (int?)(_offset + fetch) : null;
            _source = await OpenAsync(sql, size, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Sends one statement, with only the parameters it names, and opens it: one iterator, read from its start. One
        /// naming a parameter whose value cannot be sent fails by name (<see cref="CosmosQueries.Issued"/>).
        /// </summary>
        async ValueTask<IClrCursor<JsonElement>> OpenAsync(string sql, int? maxItemCount, CancellationToken cancellationToken)
        {
            var parameters = new List<CosmosParameter>(_query.Parameters.Count);
            foreach (var parameter in _query.Parameters)
                if (CosmosQueries.Names(sql, parameter.Name))
                    parameters.Add(parameter);

            var statement = CosmosQueries.Issued(_query with { Sql = sql, Parameters = parameters, MaxItemCount = maxItemCount, PointReadId = null, PointReadIds = null, Order = null, Fallbacks = null, Fallback = null });

            // Each statement's own span beneath this one, whichever advance sends it.
            var previous = Activity.Current;
            if (_activity is not null)
                Activity.Current = _activity;

            try
            {
                return await _executor.OpenAsync(statement, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                if (_activity is not null)
                    Activity.Current = previous;
            }
        }

        /// <inheritdoc />
        public override bool Read() => CosmosCursors.Wait(ReadAsync);

        /// <inheritdoc />
        public override async ValueTask<bool> ReadAsync(CancellationToken cancellationToken)
        {
            while (true)
            {
                while (_finished == false && _ready.Count > 0)
                    if (Admit(_ready.Dequeue()) is JsonElement row)
                    {
                        _current = _rowBuilder(row);
                        return true;
                    }

                if (_finished || _exhausted)
                    return Finish();

                await FillAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Passes a row in Calcite's order on, where it is not a repeat of a <c>DISTINCT</c>'s, nor before the page or past
        /// it.
        /// </summary>
        JsonElement? Admit(JsonElement row)
        {
            if (_take is long take && _taken >= take)
            {
                _finished = true;
                return null;
            }

            // A repeat ties the row it repeats, and in a sorted stream a tie class is contiguous.
            if (_program.Distinct)
            {
                if (_tie is JsonElement tie && _comparer.Compare(tie, row) == 0)
                {
                    if (_tied.Add(Identity(row)) == false)
                        return null;
                }
                else
                {
                    _tie = row;
                    _tied.Clear();
                    _tied.Add(Identity(row));
                }
            }

            if (_skipped < _skip)
            {
                _skipped++;
                return null;
            }

            _taken++;
            return row;
        }

        /// <summary>
        /// Reads from the statement until there is a row ready, or it ends.
        /// </summary>
        async ValueTask FillAsync(CancellationToken cancellationToken)
        {
            switch (_mode)
            {
                case Mode.Window:
                    await WindowAsync(cancellationToken).ConfigureAwait(false);
                    return;

                case Mode.Extreme:
                    await ExtremesAsync(cancellationToken).ConfigureAwait(false);
                    return;
            }

            while (_ready.Count == 0)
            {
                if (await _source!.ReadAsync(cancellationToken).ConfigureAwait(false) == false)
                {
                    Flush();
                    _exhausted = true;
                    return;
                }

                var row = _source.Current;
                if (Keeps(row) == false)
                    continue;

                if (_mode == Mode.Pass || _comparer.IsAnchor(row))
                {
                    Flush();
                    _ready.Enqueue(row);
                }
                else
                {
                    _run.Add(row);
                    _buffered++;
                }
            }
        }

        /// <summary>
        /// Sorts the run of rows since the last anchor and passes it on, in Calcite's order.
        /// </summary>
        void Flush()
        {
            if (_run.Count == 0)
                return;

            _run.Sort(_comparer);
            foreach (var row in _run)
                _ready.Enqueue(row);

            _run.Clear();
        }

        /// <summary>
        /// Determines whether a row of the fallback satisfies every conjunct the statement read leaves to the reader — each
        /// holding a comparison weakened in it, and each sent as <c>true</c> in place of a value no target can be sent — as
        /// Calcite answers each: see <see cref="True"/>. The statement as written needs no recheck.
        /// </summary>
        bool Keeps(JsonElement row)
        {
            foreach (var (conjunct, comparisons) in _checks)
                if (True(conjunct, comparisons, row) == false)
                    return false;

            return true;
        }

        /// <summary>
        /// Determines whether a conjunct is true of a row: an <c>AND</c> or an <c>OR</c> of its operands; a comparison as
        /// Calcite compares text, by UTF-16 code unit, the path's string as the row holds it against the string bound
        /// itself, and anything but two strings unknown; and a predicate as the service answered it, only <c>true</c>
        /// counting. Truth is all a <c>WHERE</c> keeps a row by, so unknown and false count alike.
        /// </summary>
        /// <param name="conjunct">The conjunct, or one of its nodes.</param>
        /// <param name="comparisons">The comparisons its leaves name by index, each with the value it is made against.</param>
        /// <param name="row">The row.</param>
        bool True(CosmosRecheck conjunct, IReadOnlyList<(CosmosOrderComparison Comparison, string? Value)> comparisons, JsonElement row)
        {
            switch (conjunct.Kind)
            {
                case CosmosRecheckKind.All:
                    foreach (var operand in conjunct.Operands)
                        if (True(operand, comparisons, row) == false)
                            return false;

                    return true;

                case CosmosRecheckKind.Any:
                    foreach (var operand in conjunct.Operands)
                        if (True(operand, comparisons, row))
                            return true;

                    return false;

                case CosmosRecheckKind.Predicate:
                    return CosmosKeyComparer.Member(row, conjunct.Member!).ValueKind == JsonValueKind.True;

                default:
                {
                    var (comparison, value) = comparisons[conjunct.Comparison];
                    var held = CosmosKeyComparer.Member(row, comparison.Member!);

                    if (CosmosKeyComparer.IsValue(held, CosmosOrderedKeyKind.Text) == false || value is null)
                        return false;

                    // Decoded strictly, as the order's keys are: text that is not UTF-8 has no place in Calcite's order.
                    var c = Math.Sign(string.CompareOrdinal(CosmosJson.Decode(held, CosmosKeyComparer.Ordered), value));
                    return comparison.Operator switch
                    {
                        ">" => c > 0,
                        ">=" => c >= 0,
                        "<" => c < 0,
                        "<=" => c <= 0,
                        "=" => c == 0,
                        "!=" => c != 0,
                        _ => throw new InvalidOperationException($"A comparison rechecked by {comparison.Operator}, which no writer records."),
                    };
                }
            }
        }

        /// <summary>
        /// Reads the page the service took, and passes it on sorted where its edges certify it; otherwise reads the
        /// fallback.
        /// </summary>
        async ValueTask WindowAsync(CancellationToken cancellationToken)
        {
            var rows = new List<JsonElement>();
            while (await _source!.ReadAsync(cancellationToken).ConfigureAwait(false))
                rows.Add(_source.Current);

            var certified = rows.Count == 0
                || (_offset == 0 || _comparer.IsAnchor(rows[0]))
                && (_fetch is not long fetch || rows.Count < fetch || _comparer.IsAnchor(rows[^1]))
                && (_program.Distinct == false || Distinct(rows));

            if (certified == false)
            {
                await ReissueAsync(cancellationToken).ConfigureAwait(false);
                return;
            }

            foreach (var row in rows)
                if (_comparer.IsAnchor(row) == false)
                    _buffered++;

            rows.Sort(_comparer);
            foreach (var row in rows)
                _ready.Enqueue(row);

            _exhausted = true;

            static bool Distinct(List<JsonElement> rows)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var row in rows)
                    if (seen.Add(Identity(row)) == false)
                        return false;

                return true;
            }
        }

        /// <summary>
        /// Says what a row is, for telling a repeat of a <c>DISTINCT</c>'s from another row: the bytes the service sent,
        /// one character each.
        /// </summary>
        /// <remarks>
        /// The same equality as the row's text, the bytes being UTF-8 wherever there is text, and the one that holds
        /// where they are not: decoding a row to tell it apart failed, unnamed, over text a client wrote that is not
        /// UTF-8 — before the row's reader could refuse it by name (<see cref="CosmosJson.Undecodable"/>).
        /// </remarks>
        static string Identity(JsonElement row) =>
            System.Text.Encoding.Latin1.GetString(System.Runtime.InteropServices.JsonMarshal.GetRawUtf8Value(row));

        /// <summary>
        /// Reads the aggregate's row, and replaces each extreme that is no anchor by its argument's extreme read again.
        /// </summary>
        async ValueTask ExtremesAsync(CancellationToken cancellationToken)
        {
            var rows = new List<JsonElement>();
            while (await _source!.ReadAsync(cancellationToken).ConfigureAwait(false))
                rows.Add(_source.Current);

            for (var i = 0; i < rows.Count; i++)
                foreach (var extreme in _program.Extremes)
                {
                    var answered = CosmosKeyComparer.Member(rows[i], extreme.Member);
                    if (CosmosKeyComparer.IsValue(answered, extreme.Kind) == false || CosmosServiceOrder.IsAnchor(extreme.Anchor, answered))
                        continue;

                    _activity?.SetTag("cosmos.order.reissued", true);
                    rows[i] = Replace(rows[i], extreme.Member, await RereadAsync(extreme, cancellationToken).ConfigureAwait(false));
                }

            foreach (var row in rows)
                _ready.Enqueue(row);

            _exhausted = true;
        }

        /// <summary>
        /// Reads an extreme's argument again and returns Calcite's extreme of it: of every value, or, where the values come
        /// in their order toward the extreme, of those up to the first anchor, past which none lies beyond it.
        /// </summary>
        async ValueTask<JsonElement> RereadAsync(CosmosOrderExtreme extreme, CancellationToken cancellationToken)
        {
            using var values = await OpenAsync(extreme.Reread!, null, cancellationToken).ConfigureAwait(false);

            var best = default(JsonElement);
            var any = false;

            while (await values.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var value = values.Current;
                if (CosmosKeyComparer.IsValue(value, extreme.Kind) == false)
                    continue;

                var c = any ? CosmosKeyComparer.CompareValues(value, best, extreme.Kind) : 0;
                if (any == false || (extreme.Max ? c > 0 : c < 0))
                {
                    best = value;
                    any = true;
                }

                if (extreme.Ordered && CosmosServiceOrder.IsAnchor(extreme.Anchor, value))
                    break;

                if (CosmosServiceOrder.IsAnchor(extreme.Anchor, value) == false)
                    _buffered++;
            }

            return best;
        }

        /// <summary>
        /// Returns a row with one member's value replaced, or left out where the value is undefined.
        /// </summary>
        /// <remarks>
        /// The values are copied as the service sent them, byte for byte. Written out instead, a value holding text a
        /// client wrote that is not UTF-8 came back with each such byte an escaped U+FFFD, and the row's reader read the
        /// replacement without a word, where every other reading refuses the bytes by name
        /// (<see cref="CosmosJson.Undecodable"/>). The names are the statement's own.
        /// </remarks>
        static JsonElement Replace(JsonElement row, string member, JsonElement value)
        {
            using var buffer = new MemoryStream();
            using (var writer = new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();

                foreach (var property in row.EnumerateObject())
                    if (property.NameEquals(member) == false)
                    {
                        writer.WritePropertyName(property.Name);
                        writer.WriteRawValue(System.Runtime.InteropServices.JsonMarshal.GetRawUtf8Value(property.Value), skipInputValidation: true);
                    }

                if (value.ValueKind != JsonValueKind.Undefined)
                {
                    writer.WritePropertyName(member);
                    writer.WriteRawValue(System.Runtime.InteropServices.JsonMarshal.GetRawUtf8Value(value), skipInputValidation: true);
                }

                writer.WriteEndObject();
            }

            using var document = JsonDocument.Parse(buffer.ToArray());
            return document.RootElement.Clone();
        }

        /// <summary>
        /// Records what the reader did, once the rows are out.
        /// </summary>
        bool Finish()
        {
            _finished = true;
            _activity?.SetTag("cosmos.order.buffered", _buffered);
            return false;
        }

        /// <inheritdoc />
        public override void Dispose()
        {
            _source?.Dispose();
            _source = null;

            _activity?.SetTag("cosmos.order.buffered", _buffered);
            _activity?.Dispose();
        }

        /// <inheritdoc />
        public override async ValueTask DisposeAsync()
        {
            if (_source is not null)
                await _source.DisposeAsync().ConfigureAwait(false);

            _source = null;

            _activity?.SetTag("cosmos.order.buffered", _buffered);
            _activity?.Dispose();
        }

    }

}
