using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Apache.Calcite.Cosmos.Adapter.Client;
using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Tests.Infrastructure;
using Apache.Calcite.Cosmos.Adapter.Tests.Measurements;
using Apache.Calcite.Data;
using Apache.Calcite.Extensions.Runtime;

using FluentAssertions;

using Microsoft.Azure.Cosmos;

using Xunit;

namespace Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd
{

    /// <summary>
    /// A child a schema requires beneath a parent that may be null, or that may be no object at all, answers as Calcite's own
    /// plan answers over the same documents: <c>required</c> constrains an object and says nothing of a null or a text in its
    /// place, so the child is there only where the parent is an object.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The declaration reader stated the child under the parent's presence alone, whatever the parent was declared. Over a
    /// <c>p</c> of <c>"type": ["object", "null"]</c> holding an object in two documents and a null in two, <c>p.q IS NULL</c>
    /// answered no row where Calcite answers two, <c>IS NOT NULL</c> all four, and on the emulator <c>DELETE … WHERE k = 'a'
    /// AND p.q IS NOT NULL</c> removed the document whose <c>p</c> is null, which Calcite's plan keeps.
    /// </para>
    /// <para>
    /// Each case declares <c>p</c> one way: an object or a null, OpenAPI's <c>nullable</c>, no type, an object or a
    /// text, a text or a null, a union with a null whose other branch is an object or is untyped, an <c>allOf</c>, a
    /// <c>$ref</c>, an <c>if</c>/<c>then</c> and its <c>else</c>, two levels down, a <c>dependentSchemas</c>, an
    /// <c>else</c>, a <c>then</c> whose <c>if</c> reads a value and one whose <c>if</c> requires a child, and a
    /// discriminated union, each within an untyped <c>p</c>, and an object alone as the control; the cases the
    /// measurements ran are among them as they ran them. Others require <c>q</c> at another node for the same path:
    /// beside the root's type for <c>p</c>, in an <c>allOf</c> branch's, a <c>then</c>'s, an <c>else</c>'s, a
    /// <c>dependentSchemas</c>' or an <c>anyOf</c>'s <c>properties</c>, and two levels down; at the root's, beside a
    /// type only an <c>if</c>, a <c>not</c>, a <c>then</c>, an <c>else</c>, a <c>dependentSchemas</c> or a union's
    /// branch declares; or in the branches of a discriminated <c>oneOf</c> within an untyped <c>p</c>, two and three
    /// of them, with and without a shared <c>required</c>, with the shared child pinned to <c>"abc"</c>, beside a
    /// branch typed an object, nested, and within a <c>p</c> typed an object or a text. Four require it beside a
    /// <c>oneOf</c> one of whose branches admits a text alone, its <c>type</c> in an <c>allOf</c> alone or between two
    /// others, beside a <c>$ref</c>, or in what one names. Three hold a <c>$ref</c> with something beside it, which
    /// applies too: the <c>if</c> of a <c>then</c> that requires <c>q</c>, with a <c>required</c>; the <c>k</c> of
    /// such an <c>if</c>, with a <c>const</c>; and a <c>not</c> within <c>p</c>, with a <c>required</c>. The last four
    /// are the declarations the measurements read, as written; the last three, and the one whose shared child is
    /// pinned to <c>"abc"</c>, are asked <see cref="AsWritten"/> too. Calcite's answer is its own plan over a table
    /// of the same documents, which no rule of the adapter reads. Offline each request is answered over the documents
    /// as the service answers it on the target (<see cref="DocumentRequests"/>); on an account the service answers,
    /// and a <c>COALESCE</c>, a <c>COUNT</c> and a <c>DELETE</c>, which that model does not answer, are asked too.
    /// </para>
    /// </remarks>
    public class CosmosRequiredChildTests : IClassFixture<CosmosRequiredChildTests.Fixture>
    {

        /// <summary>
        /// The class's one-time setup and teardown.
        /// </summary>
        public sealed class Fixture : IAsyncLifetime
        {

            public async ValueTask InitializeAsync() => await ClassInitialize();

            public ValueTask DisposeAsync() { ClassCleanup(); return default; }

        }

        /// <summary><c>q</c>, a string, required of <c>p</c>.</summary>
        const string Q = """ "properties": { "q": { "type": "string" } }, "required": ["q"] """;

        /// <summary>Two documents whose <c>p</c> is an object and two whose <c>p</c> is null, one of each under each <c>k</c>.</summary>
        static readonly string[] Nulls =
        [
            """{"id":"d0","k":"a","p":{"q":"x"}}""",
            """{"id":"d1","k":"a","p":null}""",
            """{"id":"d2","k":"b","p":{"q":"y"}}""",
            """{"id":"d3","k":"b","p":null}""",
        ];

        /// <summary>The same, a text and a number standing where the nulls stood.</summary>
        static readonly string[] Texts =
        [
            """{"id":"d0","k":"a","p":{"q":"x"}}""",
            """{"id":"d1","k":"a","p":"hello"}""",
            """{"id":"d2","k":"b","p":{"q":"y"}}""",
            """{"id":"d3","k":"b","p":5}""",
        ];

        /// <summary>
        /// An object holding <c>a</c> and <c>q</c>, a text, an array of an object holding <c>a</c>, and an object holding
        /// neither.
        /// </summary>
        static readonly string[] Children =
        [
            """{"id":"d0","k":"a","p":{"a":"y","q":"x"}}""",
            """{"id":"d1","k":"a","p":"hello"}""",
            """{"id":"d2","k":"b","p":[{"a":"y"}]}""",
            """{"id":"d3","k":"b","p":{"b":"y"}}""",
        ];

        /// <summary>The texts' documents, the first object holding <c>kind</c> too.</summary>
        static readonly string[] Kinded =
        [
            """{"id":"d0","k":"a","p":{"kind":"a","q":"x"}}""",
            Texts[1],
            Texts[2],
            Texts[3],
        ];

        /// <summary>A document requiring <c>k</c> and <c>p</c>, <c>p</c> declared as given.</summary>
        static string Declaring(string p, string defs = "", string k = "\"a\", \"b\"") =>
            $$"""{ "type": "object", {{defs}} "required": ["k", "p"], "properties": { "k": { "enum": [{{k}}] }, "p": {{p}} } }""";

        /// <summary><c>q</c>, the one text <c>"abc"</c>, required of <c>p</c>.</summary>
        const string Abc = """ "properties": { "q": { "enum": ["abc"] } }, "required": ["q"] """;

        /// <summary>The keys the measurements' cases of one text declare.</summary>
        const string XY = "\"x\", \"y\"";

        /// <summary>Three documents whose <c>p</c> is an object.</summary>
        static readonly string[] Objects = [Nulls[0], Nulls[2], """{"id":"d4","k":"a","p":{"q":"1"}}"""];

        /// <summary>The texts' documents, a text standing where the number stood.</summary>
        static readonly string[] ObjectsAndTexts = [Texts[0], Texts[1], Texts[2], """{"id":"d3","k":"b","p":"abc"}"""];

        /// <summary>A document requiring <c>k</c> and <c>p</c>, <c>p</c> declared at the root as given, beside the keywords given.</summary>
        static string Beside(string p, string keywords) =>
            $$"""{ "type": "object", "required": ["k", "p"], "properties": { "k": { "enum": ["a", "b"] }, "p": {{p}} }, {{keywords}} }""";

        /// <summary><c>q</c> required of <c>p</c> in an <c>allOf</c> branch's <c>properties</c>.</summary>
        const string InAllOf = $$""" "allOf": [ { "properties": { "p": { {{Q}} } } } ] """;

        /// <summary>The same in a <c>then</c>'s, its <c>if</c> holding where <c>k</c> is <c>a</c>.</summary>
        const string InThen = $$""" "if": { "properties": { "k": { "const": "a" } } }, "then": { "properties": { "p": { {{Q}} } } } """;

        /// <summary>The same in that <c>if</c>'s <c>else</c>.</summary>
        const string InElse = $$""" "if": { "properties": { "k": { "const": "a" } } }, "else": { "properties": { "p": { {{Q}} } } } """;

        /// <summary><c>p</c> an object in that <c>if</c>'s <c>then</c> alone.</summary>
        const string TypedInThen = """ "if": { "properties": { "k": { "const": "a" } } }, "then": { "properties": { "p": { "type": "object" } } } """;

        /// <summary>The texts' documents, the text and the number beneath a <c>k</c> of <c>b</c>.</summary>
        static readonly string[] TextsOfB = [Texts[0], """{"id":"d1","k":"b","p":"hello"}""", Texts[2], Texts[3]];

        /// <summary>The same in the <c>dependentSchemas</c> of <c>k</c>.</summary>
        const string InDependent = $$""" "dependentSchemas": { "k": { "properties": { "p": { {{Q}} } } } } """;

        /// <summary>The same in both branches of an <c>anyOf</c>.</summary>
        const string InAnyOf = $$""" "anyOf": [ { "properties": { "p": { {{Q}} } } }, { "properties": { "p": { {{Q}} } } } ] """;

        /// <summary><c>p</c> an object in the <c>else</c> of an <c>if</c> holding where <c>k</c> is <c>a</c>.</summary>
        const string TypedInElse = """ "if": { "properties": { "k": { "const": "a" } } }, "else": { "properties": { "p": { "type": "object" } } } """;

        /// <summary>The texts' documents, the text and the number beneath a <c>k</c> of <c>a</c>.</summary>
        static readonly string[] TextsOfA = [Texts[0], Texts[1], Texts[2], """{"id":"d3","k":"a","p":5}"""];

        /// <summary><c>p</c> an object in the <c>dependentSchemas</c> of <c>w</c>.</summary>
        const string TypedInDependent = """ "dependentSchemas": { "w": { "properties": { "p": { "type": "object" } } } } """;

        /// <summary>The texts' documents, the first object holding <c>w</c>.</summary>
        static readonly string[] TextsAndW = ["""{"id":"d0","k":"a","p":{"q":"x"},"w":1}""", Texts[1], Texts[2], Texts[3]];

        /// <summary>
        /// A union of the given keyword, one of whose branches has <c>p</c> an object and the other requires <c>w</c>.
        /// </summary>
        static string TypedInBranch(string keyword) =>
            $$""" "{{keyword}}": [ { "properties": { "p": { "type": "object" } } }, { "required": ["w"] } ] """;

        /// <summary>The texts' documents, <c>w</c> beside the text and the number.</summary>
        static readonly string[] TextsBesideW = [Texts[0], """{"id":"d1","k":"a","p":"hello","w":1}""", Texts[2], """{"id":"d3","k":"b","p":5,"w":1}"""];

        /// <summary><c>p</c> an object in an <c>if</c> alone, whose <c>then</c> pins <c>k</c> to <c>a</c>.</summary>
        const string TypedInIf = """ "if": { "properties": { "p": { "type": "object" } }, "required": ["p"] }, "then": { "properties": { "k": { "const": "a" } } } """;

        /// <summary>Objects beneath a <c>k</c> of <c>a</c>, a text beneath one of <c>b</c>, and a number.</summary>
        static readonly string[] ObjectsOfA = [Texts[0], """{"id":"d1","k":"b","p":"hello"}""", """{"id":"d2","k":"a","p":5}""", """{"id":"d3","k":"a","p":{"q":"1"}}"""];

        /// <summary><c>p</c> an object in a <c>not</c> alone, so never one.</summary>
        const string TypedInNot = """ "not": { "properties": { "p": { "type": "object" } }, "required": ["p"] } """;

        /// <summary>A text, a number and an array.</summary>
        static readonly string[] NoObjects = ["""{"id":"d0","k":"a","p":"hello"}""", """{"id":"d1","k":"b","p":5}""", """{"id":"d2","k":"a","p":[1]}"""];

        /// <summary>An object, a number, <c>true</c>, a null and an array: every kind of value but a text.</summary>
        static readonly string[] NoTexts =
            [Texts[0], """{"id":"d1","k":"a","p":5}""", """{"id":"d2","k":"b","p":true}""", Nulls[3], """{"id":"d4","k":"a","p":[1]}"""];

        /// <summary>
        /// A branch whose property <paramref name="name"/> is <paramref name="value"/>, requiring it and the text
        /// <paramref name="child"/>, with any keyword given beside.
        /// </summary>
        static string Pinned(string name, string value, string child, string beside = "") =>
            $$"""{ {{beside}} "properties": { "{{name}}": { "const": "{{value}}" }, "{{child}}": { "type": "string" } }, "required": ["{{name}}", "{{child}}"] }""";

        /// <summary>
        /// Each case: its schema, the path of the required child, and the documents it is asked over. A case's name is its
        /// container's too, so it is an identifier, which a query's <c>FROM</c> needs (<c>TODO.md</c>, <i>A container whose name
        /// is no identifier fails every query</i>).
        /// </summary>
        static readonly IReadOnlyDictionary<string, (string Schema, string Child, string[] Documents)> Cases = new Dictionary<string, (string, string, string[])>
        {
            ["object"] = (Declaring($$"""{ "type": "object", {{Q}} }"""), "$.p.q", [Nulls[0], Nulls[2], """{"id":"d4","k":"a","p":{"q":"1"}}"""]),
            ["object_or_null"] = (Declaring($$"""{ "type": ["object", "null"], {{Q}} }"""), "$.p.q", Nulls),
            ["nullable"] = (Declaring($$"""{ "type": "object", "nullable": true, {{Q}} }"""), "$.p.q", Nulls),
            ["untyped"] = (Declaring($$"""{ {{Q}} }"""), "$.p.q", Nulls),
            ["untyped_text"] = (Declaring($$"""{ {{Q}} }"""), "$.p.q", Texts),
            ["object_or_text"] = (Declaring($$"""{ "type": ["object", "string"], {{Q}} }"""), "$.p.q", [Texts[0], Texts[1], Texts[2], """{"id":"d3","k":"b","p":"abc"}"""]),
            ["text_or_null"] = (Declaring($$"""{ "type": ["string", "null"], {{Q}} }"""), "$.p.q",
                ["""{"id":"d0","k":"a","p":"hello"}""", Nulls[1], """{"id":"d2","k":"b","p":"abc"}""", Nulls[3]]),
            ["anyof_null"] = (Declaring($$"""{ "anyOf": [ { "type": "null" }, { "type": "object", {{Q}} } ] }"""), "$.p.q", Nulls),
            ["anyof_untyped"] = (Declaring($$"""{ "anyOf": [ { "type": "null" }, { {{Q}} } ] }"""), "$.p.q", [Nulls[0], Nulls[1], Nulls[2], """{"id":"d3","k":"b","p":"hello"}"""]),
            ["oneof_null"] = (Declaring($$"""{ "oneOf": [ { "type": "null" }, { "type": "object", {{Abc}} } ] }""", k: XY), "$.p.q",
                ["""{"id":"d0","k":"x","p":{"q":"abc"}}""", """{"id":"d1","k":"x","p":null}"""]),
            ["allof"] = (Declaring($$"""{ "type": ["object", "null"], "allOf": [ { {{Q}} } ] }"""), "$.p.q", Nulls),
            ["ref"] = (Declaring("""{ "$ref": "#/$defs/p" }""", $$""" "$defs": { "p": { "type": ["object", "null"], {{Q}} } }, """), "$.p.q", Nulls),
            ["if_then"] = ($$"""
                { "type": "object", "required": ["k", "p"], "properties": { "k": { "enum": ["a", "b"] }, "p": { "type": ["object", "null"] } },
                  "if": { "properties": { "k": { "const": "a" } } }, "then": { "properties": { "p": { {{Q}} } } } }
                """, "$.p.q", Nulls),
            ["if_then_else"] = ($$"""
                { "type": "object", "required": ["k", "p"], "properties": { "k": { "enum": ["a", "b"] } },
                  "if": { "properties": { "k": { "const": "a" } } },
                  "then": { "properties": { "p": { "type": ["object", "null"], {{Q}} } } },
                  "else": { "properties": { "p": { "type": "object", "nullable": true, {{Q}} } } } }
                """, "$.p.q", Nulls),
            ["nested"] = ($$"""
                { "type": "object", "required": ["k", "o"],
                  "properties": { "k": { "enum": ["a", "b"] }, "o": { "type": "object", "required": ["p"], "properties": { "p": { "type": ["object", "null"], {{Q}} } } } } }
                """, "$.o.p.q",
                [
                    """{"id":"d0","k":"a","o":{"p":{"q":"x"}}}""",
                    """{"id":"d1","k":"a","o":{"p":null}}""",
                    """{"id":"d2","k":"b","o":{"p":{"q":"y"}}}""",
                    """{"id":"d3","k":"b","o":{"p":null}}""",
                ]),
            ["nested_abc"] = ($$"""
                { "type": "object", "required": ["k", "o"],
                  "properties": { "k": { "enum": [{{XY}}] }, "o": { "type": "object", "required": ["p"], "properties": { "p": { "type": ["object", "null"], {{Abc}} } } } } }
                """, "$.o.p.q", ["""{"id":"d0","k":"x","o":{"p":{"q":"abc"}}}""", """{"id":"d1","k":"x","o":{"p":null}}"""]),
            ["enum"] = (Declaring($$"""{ "type": ["object", "null"], {{Abc}} }"""), "$.p.q", ["""{"id":"d0","k":"a","p":{"q":"abc"}}""", Nulls[1], Nulls[3]]),
            ["enum_xy"] = (Declaring($$"""{ "type": ["object", "null"], {{Abc}} }""", k: XY), "$.p.q",
                ["""{"id":"d0","k":"x","p":{"q":"abc"}}""", """{"id":"d1","k":"x","p":null}"""]),
            ["only_null"] = (Declaring($$"""{ "type": ["object", "null"], {{Abc}} }""", k: XY), "$.p.q",
                ["""{"id":"d0","k":"x","p":null}""", """{"id":"d1","k":"y","p":null}"""]),
            ["untyped_only_text"] = (Declaring($$"""{ {{Abc}} }""", k: XY), "$.p.q", ["""{"id":"d0","k":"x","p":"hello"}""", """{"id":"d1","k":"y","p":5}"""]),
            ["object_or_text_only_text"] = (Declaring($$"""{ "type": ["object", "string"], {{Abc}} }""", k: XY), "$.p.q",
                ["""{"id":"d0","k":"x","p":"hello"}""", """{"id":"d1","k":"y","p":"abc"}"""]),
            ["dependent"] = (Declaring("""{ "properties": { "q": { "type": "string" } }, "dependentSchemas": { "a": { "required": ["q"] } } }"""),
                "$.p.q", Children),
            ["else_branch"] = (Declaring("""
                { "properties": { "q": { "type": "string" } }, "if": { "properties": { "a": { "const": "x" } } }, "else": { "required": ["q"] } }
                """), "$.p.q", Children),
            ["then_values"] = (Declaring("""
                { "properties": { "kind": { "const": "a" }, "q": { "type": "string" } }, "if": { "properties": { "kind": { "const": "a" } } }, "then": { "required": ["q"] } }
                """), "$.p.q", Kinded),
            ["then_required"] = (Declaring("""
                { "properties": { "q": { "type": "string" } }, "if": { "required": ["a"] }, "then": { "required": ["q"] } }
                """), "$.p.q", Children),
            ["discriminated"] = (Declaring("""
                { "anyOf": [ { "properties": { "kind": { "const": "a" }, "q": { "type": "string" } }, "required": ["q"] },
                             { "properties": { "kind": { "const": "b" }, "q": { "type": "string" } }, "required": ["q"] } ] }
                """), "$.p.q", [Kinded[0], Kinded[1], """{"id":"d2","k":"b","p":{"kind":"b","q":"y"}}""", Kinded[3]]),
            ["allof_object"] = (Beside("""{ "type": "object" }""", InAllOf), "$.p.q", Objects),
            ["allof_object_or_null"] = (Beside("""{ "type": ["object", "null"] }""", InAllOf), "$.p.q", Nulls),
            ["allof_untyped"] = (Beside("{}", InAllOf), "$.p.q", Texts),
            ["allof_object_or_text"] = (Beside("""{ "type": ["object", "string"] }""", InAllOf), "$.p.q", ObjectsAndTexts),
            ["then_object"] = (Beside("""{ "type": "object" }""", InThen), "$.p.q", Objects),
            ["then_object_or_null"] = (Beside("""{ "type": ["object", "null"] }""", InThen), "$.p.q", Nulls),
            ["then_untyped"] = (Beside("{}", InThen), "$.p.q", Texts),
            ["then_object_or_text"] = (Beside("""{ "type": ["object", "string"] }""", InThen), "$.p.q", ObjectsAndTexts),
            ["then_typed_only"] = (Beside($$"""{ {{Q}} }""", TypedInThen), "$.p.q", TextsOfB),
            ["else_object_or_null"] = (Beside("""{ "type": ["object", "null"] }""", InElse), "$.p.q", Nulls),
            ["else_untyped"] = (Beside("{}", InElse), "$.p.q", Texts),
            ["dependent_object"] = (Beside("""{ "type": "object" }""", InDependent), "$.p.q", Objects),
            ["dependent_untyped"] = (Beside("{}", InDependent), "$.p.q", Texts),
            ["anyof_object"] = (Beside("""{ "type": "object" }""", InAnyOf), "$.p.q", Objects),
            ["anyof_object_or_text"] = (Beside("""{ "type": ["object", "string"] }""", InAnyOf), "$.p.q", ObjectsAndTexts),
            ["else_typed_only"] = (Beside($$"""{ {{Q}} }""", TypedInElse), "$.p.q", TextsOfA),
            ["dependent_typed_only"] = (Beside($$"""{ {{Q}} }""", TypedInDependent), "$.p.q", TextsAndW),
            ["anyof_typed_only"] = (Beside($$"""{ {{Q}} }""", TypedInBranch("anyOf")), "$.p.q", TextsBesideW),
            ["oneof_typed_only"] = (Beside($$"""{ {{Q}} }""", TypedInBranch("oneOf")), "$.p.q", TextsBesideW),
            ["if_typed_only"] = (Beside($$"""{ {{Q}} }""", TypedInIf), "$.p.q", ObjectsOfA),
            ["not_typed"] = (Beside($$"""{ {{Q}} }""", TypedInNot), "$.p.q", NoObjects),
            ["allof_two_down"] = ($$"""
                { "type": "object", "required": ["k", "o"],
                  "properties": { "k": { "enum": ["a", "b"] }, "o": { "type": "object", "required": ["p"], "properties": { "p": { "type": ["object", "null"] } } } },
                  "allOf": [ { "properties": { "o": { "properties": { "p": { {{Q}} } } } } } ] }
                """, "$.o.p.q",
                [
                    """{"id":"d0","k":"a","o":{"p":{"q":"x"}}}""",
                    """{"id":"d1","k":"a","o":{"p":null}}""",
                    """{"id":"d2","k":"b","o":{"p":{"q":"y"}}}""",
                    """{"id":"d3","k":"b","o":{"p":null}}""",
                ]),
            ["allof_two_down_untyped"] = ($$"""
                { "type": "object", "required": ["k", "o"],
                  "properties": { "k": { "enum": ["a", "b"] }, "o": { "type": "object", "required": ["p"], "properties": { "p": {} } } },
                  "allOf": [ { "properties": { "o": { "properties": { "p": { {{Q}} } } } } } ] }
                """, "$.o.p.q",
                [
                    """{"id":"d0","k":"a","o":{"p":{"q":"x"}}}""",
                    """{"id":"d1","k":"a","o":{"p":"hello"}}""",
                    """{"id":"d2","k":"b","o":{"p":{"q":"y"}}}""",
                    """{"id":"d3","k":"b","o":{"p":5}}""",
                ]),
            ["disc_shared"] = (Declaring($$"""{ "oneOf": [ {{Pinned("kind", "a", "q")}}, {{Pinned("kind", "b", "q")}} ] }"""), "$.p.q",
                [
                    """{"id":"d0","k":"a","p":{"kind":"a","q":"x"}}""",
                    """{"id":"d1","k":"a","p":{"kind":"b","q":"abc"}}""",
                    """{"id":"d2","k":"b","p":{"kind":"b","q":"y"}}""",
                    """{"id":"d3","k":"b","p":{"kind":"a","q":"1"}}""",
                ]),
            ["disc_unshared"] = (Declaring($$"""{ "oneOf": [ {{Pinned("kind", "a", "q")}}, {{Pinned("kind", "b", "r")}} ] }"""), "$.p.q",
                [
                    """{"id":"d0","k":"a","p":{"kind":"a","q":"x"}}""",
                    """{"id":"d1","k":"a","p":{"kind":"b","r":"y"}}""",
                    """{"id":"d2","k":"b","p":{"kind":"b","r":"z","q":"abc"}}""",
                    """{"id":"d3","k":"b","p":{"kind":"a","q":"y"}}""",
                ]),
            ["disc_three"] = (Declaring($$"""{ "oneOf": [ {{Pinned("kind", "a", "q")}}, {{Pinned("kind", "b", "q")}}, {{Pinned("kind", "c", "q")}} ] }"""), "$.p.q",
                [
                    """{"id":"d0","k":"a","p":{"kind":"a","q":"x"}}""",
                    """{"id":"d1","k":"a","p":{"kind":"b","q":"abc"}}""",
                    """{"id":"d2","k":"b","p":{"kind":"c","q":"1"}}""",
                ]),
            ["disc_typed"] = (Declaring($$"""{ "oneOf": [ {{Pinned("kind", "a", "q", "\"type\": \"object\",")}}, {{Pinned("kind", "b", "q")}} ] }"""), "$.p.q",
                [
                    """{"id":"d0","k":"a","p":{"kind":"a","q":"x"}}""",
                    """{"id":"d1","k":"a","p":"hello"}""",
                    """{"id":"d2","k":"b","p":{"kind":"b","q":"y"}}""",
                    """{"id":"d3","k":"b","p":null}""",
                ]),
            ["disc_object_or_text"] = (Declaring($$"""{ "type": ["object", "string"], "oneOf": [ {{Pinned("kind", "a", "q")}}, {{Pinned("kind", "b", "q")}} ] }"""), "$.p.q",
                [
                    """{"id":"d0","k":"a","p":{"kind":"a","q":"x"}}""",
                    """{"id":"d1","k":"b","p":{"kind":"b","q":"1"}}""",
                ]),
            ["disc_nested"] = (Declaring($$"""
                { "oneOf": [ { "properties": { "kind": { "const": "a" }, "s": { "oneOf": [ {{Pinned("tag", "x", "q")}}, {{Pinned("tag", "y", "q")}} ] } }, "required": ["kind", "s"] },
                             { "properties": { "kind": { "const": "b" } }, "required": ["kind"] } ] }
                """), "$.p.s.q",
                [
                    """{"id":"d0","k":"a","p":{"kind":"a","s":{"tag":"x","q":"x"}}}""",
                    """{"id":"d1","k":"a","p":{"kind":"b","s":"hello"}}""",
                    """{"id":"d2","k":"b","p":{"kind":"a","s":{"tag":"y","q":"abc"}}}""",
                    """{"id":"d3","k":"b","p":{"kind":"b"}}""",
                ]),
            ["oneof_allof_text"] = (Declaring($$"""{ {{Q}}, "oneOf": [ { "allOf": [ { "type": "string" } ] }, { "properties": { "q": { "type": "string" } } } ] }"""), "$.p.q",
                [Texts[0], """{"id":"d1","k":"a","p":5}""", """{"id":"d2","k":"b","p":{"q":"1"}}""", Nulls[3]]),
            ["oneof_allof_second_text"] = (Declaring("""
                { "required": ["q"], "oneOf": [ { "allOf": [ { "required": ["a"] }, { "type": "string" }, { "required": ["b"] } ] }, { "properties": { "q": { "type": "string" } } } ] }
                """), "$.p.q", NoTexts),
            ["oneof_ref_text"] = (Declaring("""
                { "required": ["q"], "oneOf": [ { "$ref": "#/$defs/O", "type": "string" }, { "properties": { "q": { "type": "string" } } } ] }
                """, """ "$defs": { "O": { "required": ["a"] } }, """), "$.p.q", NoTexts),
            ["oneof_ref_names_text"] = (Declaring("""
                { "required": ["q"], "oneOf": [ { "$ref": "#/$defs/T" }, { "properties": { "q": { "type": "string" } } } ] }
                """, """ "$defs": { "T": { "type": "string" } }, """), "$.p.q", NoTexts),
            ["if_ref_required"] = ($$"""
                { "type": "object", "required": ["k", "p"], "properties": { "k": { "enum": ["a"] }, "p": { "type": "object" } },
                  "if": { "$ref": "#/$defs/K", "required": ["m"] }, "then": { "properties": { "p": { {{Q}} } } },
                  "$defs": { "K": { "properties": { "k": { "const": "a" } } } } }
                """, "$.p.q",
                [
                    """{"id":"d0","k":"a","p":{}}""",
                    """{"id":"d1","k":"a","m":1,"p":{"q":"x"}}""",
                    """{"id":"d2","k":"a","p":{"q":"abc"}}""",
                    """{"id":"d3","k":"a","m":1,"p":{"q":"1"}}""",
                ]),
            ["if_property_ref_const"] = ($$"""
                { "type": "object", "required": ["k", "p"], "properties": { "k": { "enum": ["a", "b"] }, "p": { "type": "object" } },
                  "if": { "properties": { "k": { "$ref": "#/$defs/V", "const": "b" } } }, "then": { "properties": { "p": { {{Q}} } } },
                  "$defs": { "V": { "enum": ["a", "b"] } } }
                """, "$.p.q",
                [
                    """{"id":"d0","k":"a","p":{}}""",
                    """{"id":"d1","k":"a","p":{"q":"x"}}""",
                    """{"id":"d2","k":"b","p":{"q":"abc"}}""",
                    """{"id":"d3","k":"b","p":{"q":"1"}}""",
                ]),
            ["not_ref_required"] = (Declaring("""
                { "type": "object", "properties": { "q": { "type": "string" } }, "not": { "$ref": "#/$defs/N", "required": ["m"] } }
                """, """ "$defs": { "N": { "properties": { "q": { "const": "abc" } } } }, """), "$.p.q",
                [
                    """{"id":"d0","k":"a","p":{}}""",
                    """{"id":"d1","k":"a","p":{"q":"abc"}}""",
                    """{"id":"d2","k":"b","p":{"m":1,"q":"x"}}""",
                    """{"id":"d3","k":"b","p":{"q":"1"}}""",
                ]),
            ["disc_shared_abc"] = (Declaring("""
                { "oneOf": [ { "properties": { "kind": { "const": "a" }, "q": { "const": "abc" } }, "required": ["kind", "q"] },
                             { "properties": { "kind": { "const": "b" }, "q": { "const": "abc" } }, "required": ["kind", "q"] } ] }
                """, k: "\"z\""), "$.p.q", ["""{"id":"d0","k":"z","p":{"kind":"a","q":"abc"}}""", """{"id":"d1","k":"z","p":{"kind":"b","q":"abc"}}"""]),
            ["tied"] = ("""
                { "type": "object", "required": ["k"],
                  "properties": { "k": { "enum": ["a", "b"] }, "p": { "type": "object", "properties": { "b": { "enum": ["true", "12"] }, "c": { "enum": ["true", "12"] } }, "required": ["b"] } },
                  "oneOf": [ { "properties": { "k": { "const": "a" }, "p": { "properties": { "b": { "const": "true" }, "c": { "const": "12" } }, "required": ["c"] } }, "required": ["p"] },
                             { "properties": { "k": { "const": "b" }, "p": { "properties": { "b": { "const": "12" }, "c": { "const": "true" } }, "required": ["c"] } }, "required": ["p"] } ] }
                """, "$.p.c", ["""{"id":"d0","k":"a","p":{"b":"true","c":"12"}}""", """{"id":"d1","k":"b","p":{"b":"12","c":"true"}}"""]),
            ["allof_abc"] = ("""
                { "type": "object", "required": ["k", "p"], "properties": { "k": { "enum": ["z"] }, "p": { "type": "object" } },
                  "allOf": [ { "properties": { "p": { "properties": { "q": { "const": "abc" } }, "required": ["q"] } } } ] }
                """, "$.p.q", ["""{"id":"d0","k":"z","p":{"q":"abc"}}""", """{"id":"d1","k":"z","p":{"q":"abc","w":1}}"""]),
            ["then_abc"] = ("""
                { "type": "object", "required": ["k", "p"], "properties": { "k": { "enum": ["z"] }, "p": { "type": "object" } },
                  "if": { "properties": { "k": { "const": "z" } } }, "then": { "properties": { "p": { "properties": { "q": { "const": "abc" } }, "required": ["q"] } } } }
                """, "$.p.q", ["""{"id":"d0","k":"z","p":{"q":"abc"}}""", """{"id":"d1","k":"z","p":{"q":"abc","w":1}}"""]),
            ["disc_abc"] = ("""
                { "type": "object", "required": ["p"],
                  "properties": { "p": { "oneOf": [ { "properties": { "kind": { "const": "a" }, "q": { "const": "abc" } }, "required": ["kind", "q"] },
                                                    { "properties": { "kind": { "const": "b" }, "r": { "const": "xyz" } }, "required": ["kind", "r"] } ] } } }
                """, "$.p.q", ["""{"id":"d0","k":"a","p":{"kind":"a","q":"abc"}}""", """{"id":"d1","k":"b","p":{"kind":"b","r":"xyz"}}"""]),
        };

        /// <summary>
        /// The statements the measurements put to the declarations of the last three cases, as they wrote them, but the
        /// third's <c>NOT</c>, which answers where Calcite fails on every document and is left to a change of its own; the
        /// first two's are put to <c>disc_shared_abc</c> too. Each is a condition as <see cref="Offline"/> writes one:
        /// casts of a child that fail on every document, beside a pin, beneath a <c>NOT</c>, in a <c>CASE</c> and beside a
        /// true side.
        /// </summary>
        public static TheoryData<string, string> AsWritten =>
        [
            .. new[] { "allof_abc", "then_abc", "disc_shared_abc" }.SelectMany(name => new[]
            {
                "CAST({q} AS INTEGER) = 1 AND {k} = 'z'",
                "NOT (CAST({q} AS INTEGER) = 1) AND {k} = 'z'",
                "CASE WHEN {k} = 'z' THEN CAST({q} AS INTEGER) = 1 ELSE TRUE END",
                "CAST({q} AS INTEGER) = 1 OR {k} = 'z'",
            }.Select(condition => (name, condition))),
            .. new[]
            {
                "CAST({q} AS INTEGER) = 1 OR CAST(JSON_VALUE({d}, '$.p.r') AS INTEGER) = 1",
                "CASE WHEN JSON_VALUE({d}, '$.p.kind') = 'a' THEN CAST({q} AS INTEGER) = 1 ELSE CAST(JSON_VALUE({d}, '$.p.r') AS INTEGER) = 1 END",
            }.Select(condition => ("disc_abc", condition)),
        ];

        /// <summary>
        /// The conditions asked offline, <c>{q}</c> the child, <c>{child}</c> the child's path, <c>{parent}</c> its parent's
        /// path and <c>{k}</c> the discriminator, each read from the document <c>{d}</c>: those of the measurements that
        /// found the claim, one of each kind beside them, three that show the parent a value, of which only the equality to a
        /// text shows the adapter it is not null, and one that shows a child of the parent there.
        /// </summary>
        public static TheoryData<string, string> Offline =>
        [
            .. Cases.Keys.SelectMany(name => new[]
            {
                "{q} IS NULL",
                "{q} IS NOT NULL",
                "{q} = 'x' OR {q} IS NULL",
                "{q} = 'abc'",
                "{q} <> 'abc'",
                "JSON_EXISTS({d}, '{child}')",
                "CAST({q} AS INTEGER) = 1 AND {k} = 'z'",
                "(CAST({q} AS INTEGER) = 1) IS NOT TRUE AND {k} = 'z'",
                "CASE WHEN {q} IS NULL THEN 'none' ELSE {q} END = 'none'",
                "{k} = 'a' AND {q} IS NULL",
                "{q} IS NULL AND INITCAP({k}) = 'A'",
                "JSON_VALUE({d}, '{parent}') IS NOT NULL AND {q} IS NULL",
                "JSON_VALUE({d}, '{parent}') = 'hello' AND {q} IS NULL",
                "JSON_VALUE({d}, '{parent}') IN ('hello', '5') AND {q} IS NULL",
                "JSON_VALUE({d}, '{parent}.a') = 'y' AND {q} IS NULL",
            }.Select(condition => (name, condition))),
        ];

        /// <summary>
        /// The statements asked of an account, each a condition as <see cref="Offline"/> writes one: rows, a count written
        /// <c>COUNT</c> before it, or a <c>DELETE</c>.
        /// </summary>
        public static TheoryData<string, string> Live =>
        [
            .. Cases.Keys.SelectMany(name => new[]
            {
                "{q} IS NULL",
                "{q} IS NOT NULL",
                "COALESCE({q}, 'n') = 'n'",
                "CASE WHEN {q} IS NULL THEN 'none' ELSE {q} END = 'none'",
                "{q} IS NULL AND INITCAP({k}) = 'A'",
                "COUNT {q} IS NULL",
                "DELETE {k} = 'a' AND {q} IS NOT NULL",
                "DELETE {k} = 'a' AND {q} = 'abc'",
                "DELETE JSON_VALUE({d}, '{parent}') IS NOT NULL AND {q} IS NULL",
                "DELETE {q} IS NULL",
                "DELETE {q} = 'abc'",
                "COUNT JSON_VALUE({d}, '{parent}') IN ('hello', '5') AND {q} IS NULL",
                "DELETE JSON_VALUE({d}, '{parent}') = 'hello' AND {q} IS NULL",
                "DELETE JSON_VALUE({d}, '{parent}.a') = 'y' AND {q} IS NULL",
            }.Select(condition => (name, condition))),
        ];

        /// <summary>A condition written over the document <paramref name="d"/>.</summary>
        static string Written(string condition, string d, string child) => condition
            .Replace("{q}", $"JSON_VALUE({{d}}, '{child}')", StringComparison.Ordinal)
            .Replace("{k}", "JSON_VALUE({d}, '$.k')", StringComparison.Ordinal)
            .Replace("{child}", child, StringComparison.Ordinal)
            .Replace("{parent}", child[..child.LastIndexOf('.')], StringComparison.Ordinal)
            .Replace("{d}", d, StringComparison.Ordinal);

        /// <summary>What a statement answered: its rows in order, each its columns' text, or the exception it raised.</summary>
        static (List<string>? Rows, Exception? Raised) Run(DbConnection connection, string sql)
        {
            try
            {
                using var command = connection.CreateCommand();
                command.CommandText = sql;
                using var reader = command.ExecuteReader();
                var rows = new List<string>();
                while (reader.Read())
                    rows.Add(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)!);

                rows.Sort(StringComparer.Ordinal);
                return (rows, null);
            }
            catch (Exception e)
            {
                DocumentRequests.IsRefusal(e).Should().BeFalse("the model answers every request of {0}: {1}", sql, e.Message);
                return (null, e);
            }
        }

        /// <summary>Calcite's own plan of a statement over a table of the documents, <c>{T}</c> its table and <c>{id}</c> a document's id.</summary>
        static (List<string>? Rows, Exception? Raised) Calcite(DbConnection calcite, string[] documents, string statement, string condition, string child)
        {
            var table = MaterialisedTable.Of(documents).AddTo(calcite);
            return Run(calcite, statement
                .Replace("{id}", "JSON_VALUE(c.\"d\", '$.id')", StringComparison.Ordinal)
                .Replace("{T}", $"\"{table}\"", StringComparison.Ordinal)
                .Replace("{where}", Written(condition, "c.\"d\"", child), StringComparison.Ordinal));
        }

        /// <summary>
        /// An executor that answers every request over the documents it holds as the service answers it on a target, its
        /// <c>WHERE</c> evaluated on each document (<see cref="DocumentRequests"/>).
        /// </summary>
        sealed class ServiceExecutor(CosmosServiceTarget target) : ICosmosQueryExecutor
        {

            public string[] Documents { get; set; } = [];

            public ValueTask<IClrCursor<JsonElement>> OpenAsync(CosmosQuery query, PartitionKey? partitionKey = null, CancellationToken cancellationToken = default) =>
                new(ListCursor.Documents(DocumentRequests.Answer(query, partitionKey, Documents, target)));

        }

        /// <summary>
        /// Each condition answers as Calcite's own plan answers over the same documents, offline, under both targets: the
        /// same rows where Calcite answers over every document; where it fails, the same rows over each document it answers
        /// alone, and a failure of the same kind where it fails on each.
        /// </summary>
        [Theory]
        [MemberData(nameof(Offline))]
        [MemberData(nameof(AsWritten))]
        public void AConditionOnARequiredChildAnswersAsCalcitesPlan(string name, string condition)
        {
            var (schema, child, documents) = Cases[name];
            const string Rows = "SELECT {id} FROM {T} AS c WHERE {where}";
            using var calcite = MaterialisedTable.Open();
            var whole = Calcite(calcite, documents, Rows, condition, child);
            var alone = whole.Raised is null ? [] : documents.Select(d => Calcite(calcite, [d], Rows, condition, child)).ToArray();

            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                var executor = new ServiceExecutor(target);
                var table = new CosmosTable(TestReasoning.Bind(new CosmosContainerMetadata("items", ["/pk"]))
                    .WithFacts(CosmosSchemaRecognition.ReadFrom(JsonNode.Parse(schema)!)).WithServiceTarget(target), executor);
                using var source = new CalciteDataSourceBuilder(new CalciteConnectionStringBuilder
                {
                    Model = "inline:{\"version\":\"1.0\",\"defaultSchema\":\"adhoc\",\"schemas\":[{\"name\":\"adhoc\"}]}",
                    Schema = "adhoc",
                    CaseSensitive = true,
                }.ConnectionString).ConfigureRootSchema(root => root.add("items", table)).Build();
                using var connection = source.OpenConnection();

                var sql = $"SELECT c.\"id\" FROM \"items\" AS c WHERE {Written(condition, "c.\"DOC\"", child)}";
                (List<string>? Rows, Exception? Raised) Adapter(string[] over)
                {
                    executor.Documents = over;
                    return Run(connection, sql);
                }

                var because = $"{condition} over {name} under {target}";
                if (whole.Raised is null)
                {
                    var answered = Adapter(documents);
                    answered.Raised.Should().BeNull(because);
                    answered.Rows.Should().Equal(whole.Rows, because);
                }
                else if (alone.All(a => a.Raised is not null))
                {
                    var raised = Adapter(documents).Raised;
                    raised.Should().NotBeNull(because + ", which Calcite fails on every document");
                    raised!.GetBaseException().GetType().Should().Be(whole.Raised.GetBaseException().GetType(), because);
                }
                else
                {
                    for (var i = 0; i < documents.Length; i++)
                    {
                        if (alone[i].Raised is not null)
                            continue;

                        var answered = Adapter([documents[i]]);
                        answered.Raised.Should().BeNull(because + " over " + documents[i]);
                        answered.Rows.Should().Equal(alone[i].Rows, because + " over " + documents[i]);
                    }
                }
            }
        }

        static string Endpoint => CosmosEmulator.Endpoint!;
        static string Key => CosmosEmulator.Key!;

        static bool IsEmulator => CosmosEmulator.IsEmulator;

        static string DatabaseName => CosmosEmulator.DatabaseName("required");

        static CosmosClient? _client;
        static Database? _made;
        static string? _initializationFailure;

        static async Task ClassInitialize()
        {
            // A model names its schema factory by type name, resolved through IKVM, and only finds it if the assembly is
            // loaded.
            _ = new CosmosSchemaFactory();

            var options = new CosmosClientOptions
            {
                ConnectionMode = ConnectionMode.Gateway,
                RequestTimeout = TimeSpan.FromSeconds(IsEmulator ? 5 : 30),
                MaxRetryAttemptsOnRateLimitedRequests = 0,
            };

            if (IsEmulator)
            {
                options.LimitToEndpoint = true;
                options.ServerCertificateCustomValidationCallback = (_, _, _) => true;
            }

            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(IsEmulator ? 60 : 300));
                var client = new CosmosClient(Endpoint, Key, options);

                // On an account the name is the framework's alone, so what a run killed part-way left goes first: every
                // container is seeded afresh.
                try { await client.GetDatabase(DatabaseName).DeleteAsync(cancellationToken: cts.Token); } catch (CosmosException) { }
                var database = (await client.CreateDatabaseIfNotExistsAsync(DatabaseName, cancellationToken: cts.Token)).Database;
                _made = database;

                foreach (var name in Cases.Keys)
                {
                    await database.CreateContainerIfNotExistsAsync(new ContainerProperties(name, "/k"), cancellationToken: cts.Token);
                    await Seed(database.GetContainer(name), Cases[name].Documents, cts.Token);
                }

                _client = client;
            }
            catch (Exception e)
            {
                _initializationFailure = e.Message;
                _client = null;
            }
        }

        /// <summary>Writes the documents, each under its <c>k</c>, over whatever holds its id.</summary>
        static async Task Seed(Container container, string[] documents, CancellationToken cancellationToken)
        {
            foreach (var json in documents)
            {
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
                using var doc = JsonDocument.Parse(json);
                var key = new PartitionKey(doc.RootElement.GetProperty("k").GetString());
                using var written = await container.UpsertItemStreamAsync(stream, key, cancellationToken: cancellationToken);
                written.EnsureSuccessStatusCode();
            }
        }

        static void ClassCleanup()
        {
            // The database the class made, half made among them: none where it reached no service.
            try { _made?.DeleteAsync().GetAwaiter().GetResult(); } catch (CosmosException) { }

            _client?.Dispose();
            _client = null;
            _made = null;
        }

        static void RequireService()
        {
            if (_client is null)
                Assert.Skip("These need a service. " + (_initializationFailure ?? "No account is reachable at " + Endpoint));
        }

        /// <summary>Every case's container, declared its schema.</summary>
        static string Model => $$"""
        {
          "version": "1.0",
          "defaultSchema": "COSMOS",
          "schemas": [
            {
              "name": "COSMOS",
              "type": "custom",
              "factory": "Apache.Calcite.Cosmos.Adapter.CosmosSchemaFactory, Apache.Calcite.Cosmos.Adapter",
              "operand": {
                "endpoint": "{{Endpoint}}",
                "key": "{{Key}}",
                "serviceTarget": "{{CosmosEmulator.ServiceTargetOperand}}",
                "database": "{{DatabaseName}}",
                "containers": [ {{string.Join(", ", Cases.Select(c => $$"""{ "name": "{{c.Key}}", "schema": {{c.Value.Schema}} }"""))}} ],
                "connectionMode": "gateway"
              }
            }
          ]
        }
        """;

        /// <summary>The ids a container holds, read through the SDK.</summary>
        static async Task<List<string>> Held(Container container)
        {
            var ids = new List<string>();
            using var feed = container.GetItemQueryIterator<string>("SELECT VALUE c.id FROM c");
            while (feed.HasMoreResults)
                ids.AddRange(await feed.ReadNextAsync(TestContext.Current.CancellationToken));

            ids.Sort(StringComparer.Ordinal);
            return ids;
        }

        /// <summary>
        /// Each statement answers on the account as Calcite's own plan answers over the same documents: the same rows, the
        /// same count, and a <c>DELETE</c> removes exactly the documents Calcite's plan selects, every other one kept.
        /// </summary>
        [Theory]
        [MemberData(nameof(Live))]
        public async Task AStatementOnARequiredChildAnswersAsCalcitesPlanOnTheService(string name, string statement)
        {
            RequireService();

            var (_, child, documents) = Cases[name];
            var (kind, condition) = statement.StartsWith("COUNT ", StringComparison.Ordinal) ? ("COUNT", statement[6..])
                : statement.StartsWith("DELETE ", StringComparison.Ordinal) ? ("DELETE", statement[7..])
                : ("ROWS", statement);
            using var calcite = MaterialisedTable.Open();
            var selected = kind == "COUNT" ? "SELECT COUNT(*) FROM {T} AS c WHERE {where}" : "SELECT {id} FROM {T} AS c WHERE {where}";
            var expected = Calcite(calcite, documents, selected, condition, child);
            expected.Raised.Should().BeNull("Calcite answers {0} over {1}", statement, name);

            await using var connection = new CalciteConnection(new CalciteConnectionStringBuilder { Model = "inline:" + Model, CaseSensitive = true }.ConnectionString);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await TestReasoning.Ready(connection, "COSMOS", name);

            var where = Written(condition, "c.\"DOC\"", child);
            var because = $"{statement} over {name}";
            if (kind == "DELETE")
            {
                var container = _client!.GetDatabase(DatabaseName).GetContainer(name);
                try
                {
                    await using var command = connection.CreateCommand();
                    command.CommandText = $"DELETE FROM \"COSMOS\".\"{name}\" AS c WHERE {where}";
                    var changed = await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);

                    (await Held(container)).Should().Equal(documents.Select(d => JsonNode.Parse(d)!["id"]!.GetValue<string>()).Except(expected.Rows!).Order(StringComparer.Ordinal),
                        because + " removes the documents Calcite's plan selects and keeps every other one");
                    changed.Should().Be(expected.Rows!.Count, because);
                }
                finally
                {
                    await Seed(container, documents, TestContext.Current.CancellationToken);
                }
            }
            else
            {
                var answered = Run(connection, (kind == "COUNT" ? "SELECT COUNT(*)" : "SELECT c.\"id\"") + $" FROM \"COSMOS\".\"{name}\" AS c WHERE {where}");
                answered.Raised.Should().BeNull(because);
                answered.Rows.Should().Equal(expected.Rows, because);
            }
        }

    }

}
