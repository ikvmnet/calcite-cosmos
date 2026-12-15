using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Coverage
{

    /// <summary>
    /// Reads the adapter assembly's method bodies and finds every member that decides on a Rex node or a plan object, and
    /// every decision point the adapter registers, the reads <c>rex-deciders.tsv</c> classes (<see cref="RexDecidersTests"/>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>What a read is.</b> A member is flagged for each of seven kinds of instruction in its body, each named as a read:
    /// </para>
    /// <list type="number">
    /// <item><description>
    /// A call of a method, or a load of a field, of a type in <c>org.apache.calcite.rex</c> that gives a value: a boolean, a
    /// number, a text, a kind, an operator, a type, anything but nothing, a Rex type itself, a collection or a visitor's
    /// result. So <c>getKind</c>, <c>getOperator</c>, <c>getType</c>, <c>isA</c>, <c>isAlwaysTrue</c>, a literal's value
    /// readers and <c>RexUtil.isDeterministic</c> are reads, and walking to an operand or building a node is not. The
    /// builders, which read no node, are left out. A question Calcite answers about a node elsewhere is a read too: a call
    /// of a Calcite method that takes a Rex node and gives such a value, other than a plan node, a builder or a cluster,
    /// as <c>Strong.policy</c>, the inputs a node reads and a distinct row count are.
    /// </description></item>
    /// <item><description>
    /// A test of a node's class, an <c>isinst</c> on a type in <c>org.apache.calcite.rex</c>, or LINQ's <c>OfType</c> over
    /// one. A <c>castclass</c> throws on a mismatch and branches on nothing, so it is not a read.
    /// </description></item>
    /// <item><description>
    /// A call of, or a delegate made over, a member the inventory marks a reader, so a member that decides through a
    /// helper is flagged as a direct reader is.
    /// </description></item>
    /// <item><description>
    /// A read of a plan object a push branches on: an aggregate call's modifiers or function, an aggregate's grouping, a
    /// join's type and whether its condition is an equality of keys, a traversal's ordinality, a collation's keys and each
    /// key's direction and placement of nulls, or a type's name or nullability.
    /// </description></item>
    /// <item><description>
    /// A decision point: a rule's <c>matches</c>, a node's <c>CanImplement</c>, and the admission predicate a converter rule
    /// hands to <c>withConversion</c>, made as a <c>DelegatePredicate</c>.
    /// </description></item>
    /// <item><description>
    /// An equality of Rex nodes or of types: a call of <c>Equals</c> or Java's <c>equals</c> where either side is statically
    /// a Rex type or a <c>RelDataType</c>; an operation of a collection or of LINQ that compares a key or an element of a
    /// Rex type with others, a set's <c>Contains</c> and <c>Add</c>, a dictionary's indexer and <c>Distinct</c> among them,
    /// and a Java collection's with an argument of one; and either over a record whose equality the compiler wrote over a
    /// node's. A side's static type is read off the evaluation stack, each value typed by the instruction that pushed it.
    /// An identity, <c>ReferenceEquals</c>, compares no two nodes and is not a read. Two Java collections compared whole
    /// are not seen: the class library erases what they hold.
    /// </description></item>
    /// <item><description>
    /// A visitor's flag: a read, from outside it, of a property or a field of one of the adapter's own Rex visitors, which a
    /// visit set, as a shuttle that records that it met a reference it cannot rewrite.
    /// </description></item>
    /// </list>
    /// <para>
    /// <b>Members, not methods.</b> A member is a type and a name, its overloads one member. A lambda's or a local function's
    /// generated method, and an iterator's or an async method's state machine, whose <c>MoveNext</c> holds the body's reads,
    /// are read as the member that declares them: a state machine by the attribute naming its type, a generated method by
    /// the name the compiler gives it, inside the nearest type the compiler did not generate. A property's accessors are
    /// the property. A member the compiler writes beside the source's, a record's printing and equality and an
    /// auto-property's accessors, is not read: it decides nothing a push branches on.
    /// </para>
    /// <para>
    /// <b>Readers.</b> The scan says of each flagged member whether another member calls it or makes a delegate over it
    /// (<see cref="RexDeciderSite.Called"/>). The inventory marks every such member a reader, whatever its result's type, so
    /// that a member reaching a read through a helper is flagged however the helper hands its answer back: a boolean, a
    /// record of the conjuncts it admitted, a scope, a tuple of lists or a refusal it raises.
    /// </para>
    /// </remarks>
    internal static class RexDeciderScan
    {

        /// <summary>The namespaces of Calcite.</summary>
        const string Calcite = "org.apache.calcite";

        /// <summary>The namespace whose calls and class tests are a Rex read.</summary>
        const string Rex = "org.apache.calcite.rex";

        /// <summary>The prefix a type's key leaves out.</summary>
        const string Root = "Apache.Calcite.Cosmos.";

        /// <summary>The Rex types that walk nodes, a visitor's bases.</summary>
        static readonly HashSet<string> Walkers = new(StringComparer.Ordinal)
        {
            "RexShuttle", "RexVisitor", "RexVisitorImpl", "RexBiVisitor", "RexBiVisitorImpl", "RexBiShuttle",
        };

        /// <summary>The Rex types that build nodes or walk them, which read none.</summary>
        static readonly HashSet<string> Builders = new(Walkers.Append("RexBuilder").Append("RexProgramBuilder"), StringComparer.Ordinal);

        /// <summary>The .NET collections that hold keys, a set's elements among them.</summary>
        static readonly HashSet<string> Keyed = new(StringComparer.Ordinal)
        {
            "System.Collections.Generic.Dictionary`2", "System.Collections.Generic.IDictionary`2", "System.Collections.Generic.IReadOnlyDictionary`2",
            "System.Collections.Generic.SortedDictionary`2", "System.Collections.Concurrent.ConcurrentDictionary`2", "System.Collections.Immutable.ImmutableDictionary`2",
            "System.Collections.Frozen.FrozenDictionary`2", "System.Collections.Generic.HashSet`1", "System.Collections.Generic.ISet`1",
            "System.Collections.Generic.IReadOnlySet`1", "System.Collections.Generic.SortedSet`1", "System.Collections.Immutable.ImmutableHashSet`1",
            "System.Collections.Frozen.FrozenSet`1", "System.Collections.Generic.EqualityComparer`1", "System.Collections.Generic.IEqualityComparer`1",
        };

        /// <summary>The members of a keyed collection that compare a key with those it holds.</summary>
        static readonly HashSet<string> KeyedLookups = new(StringComparer.Ordinal)
        {
            "Contains", "ContainsKey", "TryGetValue", "GetValueOrDefault", "TryAdd", "Add", "Remove", "get_Item", "set_Item", "GetOrAdd", "AddOrUpdate",
            "SetEquals", "Overlaps", "IsSubsetOf", "IsSupersetOf", "IsProperSubsetOf", "IsProperSupersetOf", "UnionWith", "IntersectWith", "ExceptWith",
            "SymmetricExceptWith", "Equals",
        };

        /// <summary>The members of a sequence that compare an element with those it holds.</summary>
        static readonly HashSet<string> SequenceLookups = new(StringComparer.Ordinal) { "Contains", "IndexOf", "LastIndexOf", "Remove" };

        /// <summary>
        /// LINQ's operators that compare elements or keys, by the position of the method's type argument compared: the
        /// element's, the key's, or a join's key's.
        /// </summary>
        static readonly Dictionary<string, int> Linq = new(StringComparer.Ordinal)
        {
            ["Contains"] = 0, ["SequenceEqual"] = 0, ["Distinct"] = 0, ["Union"] = 0, ["Intersect"] = 0, ["Except"] = 0, ["ToHashSet"] = 0,
            ["DistinctBy"] = 1, ["UnionBy"] = 1, ["IntersectBy"] = 1, ["ExceptBy"] = 1, ["GroupBy"] = 1, ["ToDictionary"] = 1, ["ToLookup"] = 1,
            ["CountBy"] = 1, ["AggregateBy"] = 1, ["Join"] = 2, ["GroupJoin"] = 2,
        };

        /// <summary>A Java collection's members that compare their argument with what it holds: a set's <c>add</c> among them.</summary>
        static readonly HashSet<string> JavaLookups = new(StringComparer.Ordinal)
        {
            "contains", "containsKey", "containsValue", "indexOf", "lastIndexOf", "remove", "get", "put", "putIfAbsent", "getOrDefault",
        };

        /// <summary>Each opcode's shape: its operand, its stack behaviour and its flow, by value.</summary>
        static readonly Dictionary<ushort, System.Reflection.Emit.OpCode> Codes = typeof(System.Reflection.Emit.OpCodes)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(f => (System.Reflection.Emit.OpCode)f.GetValue(null)!)
            .ToDictionary(o => unchecked((ushort)o.Value));

        /// <summary>The collections a call that walks a node returns, which are structure, not a value.</summary>
        static readonly string[] Collections =
        {
            "java.util.List", "java.util.Set", "java.util.Collection", "java.util.Map", "java.util.SortedSet", "java.util.NavigableSet",
            "java.lang.Iterable", "java.util.Iterator", "com.google.common.collect.",
        };

        /// <summary>
        /// What a call that takes a node but is declared outside <c>org.apache.calcite.rex</c> builds rather than answers: a
        /// plan node, a builder, a cluster.
        /// </summary>
        static readonly string[] Structure =
        {
            "org.apache.calcite.rel.core.", "org.apache.calcite.rel.logical.", "org.apache.calcite.rel.RelNode", "org.apache.calcite.tools.", "org.apache.calcite.plan.RelOptCluster",
        };

        /// <summary>An aggregate call's modifiers and function.</summary>
        static readonly HashSet<string> AggregateReads = new(StringComparer.Ordinal)
        {
            "isDistinct", "isApproximate", "ignoreNulls", "hasFilter", "filterArg", "distinctKeys", "collation", "getCollation", "getAggregation",
        };

        /// <summary>The names of the members of Calcite's plan objects a push branches on, wherever they are declared.</summary>
        static readonly HashSet<string> PlanReads = new(StringComparer.Ordinal)
        {
            "getJoinType", "joinType", "withOrdinality", "getFieldCollations",
        };

        /// <summary>
        /// The members of Calcite's plan objects a push branches on, by the type that declares them: an aggregate's grouping,
        /// whether a join's condition is an equality of keys, and a collation key's direction and where it places nulls.
        /// </summary>
        static readonly HashSet<string> DeclaredPlanReads = new(StringComparer.Ordinal)
        {
            "Aggregate.getGroupType", "JoinInfo.isEqui", "RelFieldCollation.getDirection", "RelFieldCollation.direction",
            "RelFieldCollation.getNullDirection", "RelFieldCollation.nullDirection",
        };

        /// <summary>A type's name and nullability, read off a type of <c>org.apache.calcite.rel.type</c> or <c>org.apache.calcite.sql.type</c>.</summary>
        static readonly HashSet<string> TypeReads = new(StringComparer.Ordinal)
        {
            "getSqlTypeName", "isNullable",
        };

        /// <summary>
        /// Scans <paramref name="assembly"/>, flagging a call of each member of <paramref name="readers"/> as a read.
        /// </summary>
        /// <param name="assembly">The assembly to scan.</param>
        /// <param name="readers">The members the inventory marks readers, by key.</param>
        /// <returns>
        /// Each flagged member by key, with its reads, the source file its first body is in, and whether another member calls
        /// it.
        /// </returns>
        public static IReadOnlyDictionary<RexDeciderMember, RexDeciderSite> Scan(Assembly assembly, IReadOnlySet<RexDeciderMember> readers)
        {
            var path = assembly.Location;
            using var stream = File.OpenRead(path);
            using var pe = new PEReader(stream);
            var md = pe.GetMetadataReader();
            var files = Files(path);
            var machines = StateMachines(md);
            var visitors = Visitors(md);
            var names = new Names(md);
            Records(md, pe, names);
            var sites = new Dictionary<RexDeciderMember, (SortedSet<string> Reads, string? File)>();
            var called = new HashSet<RexDeciderMember>();

            foreach (var typeHandle in md.TypeDefinitions)
            {
                var type = md.GetTypeDefinition(typeHandle);
                foreach (var methodHandle in type.GetMethods())
                {
                    var method = md.GetMethodDefinition(methodHandle);
                    var member = MemberOf(md, typeHandle, methodHandle, machines);
                    if (member is null)
                        continue;

                    var name = md.GetString(method.Name);
                    var own = name.StartsWith('<') == false && md.GetString(type.Name).StartsWith('<') == false && machines.ContainsKey(typeHandle) == false;
                    if (own && IsCompilerGenerated(md, method))
                        continue;

                    var reads = new SortedSet<string>(StringComparer.Ordinal);
                    if (name == "matches" && method.GetParameters().Count == 1)
                        reads.Add("decision: matches");
                    if (name == "CanImplement")
                        reads.Add("decision: CanImplement");

                    if (method.RelativeVirtualAddress != 0)
                        foreach (var step in Steps(md, pe.GetMethodBody(method.RelativeVirtualAddress), typeHandle, method, names, member.Value))
                            switch (step.Code)
                            {
                                case ILOpCode.Call:
                                case ILOpCode.Callvirt:
                                case ILOpCode.Newobj:
                                case ILOpCode.Ldftn:
                                case ILOpCode.Ldvirtftn:
                                    {
                                        if (names.MethodRead(step.Token, step.Code) is { } read)
                                            reads.Add(read);
                                        if (names.ClassTest(step.Token) is { } test)
                                            reads.Add(test);
                                        if (names.EqualityRead(step.Token, step.Code, step.Stack) is { } equality)
                                            reads.Add(equality);
                                        if (names.VisitorRead(step.Token, step.Code, visitors, member.Value) is { } flag)
                                            reads.Add(flag);
                                        var callee = names.Own(step.Token, machines);
                                        if (callee is { } c && c != member)
                                        {
                                            called.Add(c);
                                            if (readers.Contains(c))
                                                reads.Add("reader: " + c);
                                        }
                                        break;
                                    }
                                case ILOpCode.Ldfld:
                                case ILOpCode.Ldflda:
                                case ILOpCode.Ldsfld:
                                case ILOpCode.Ldsflda:
                                    {
                                        if (names.FieldRead(step.Token) is { } read)
                                            reads.Add(read);
                                        if (names.VisitorRead(step.Token, step.Code, visitors, member.Value) is { } flag)
                                            reads.Add(flag);
                                        break;
                                    }
                                case ILOpCode.Isinst:
                                    {
                                        var tested = names.TypeName(step.Token);
                                        if (tested.Namespace == Rex)
                                            reads.Add("is " + tested.Name);
                                        break;
                                    }
                            }

                    if (reads.Count == 0)
                        continue;
                    if (!sites.TryGetValue(member.Value, out var site))
                        sites[member.Value] = site = (new SortedSet<string>(StringComparer.Ordinal), null);
                    site.Reads.UnionWith(reads);
                    if (site.File is null && files.TryGetValue(methodHandle, out var file))
                        sites[member.Value] = (site.Reads, file);
                }
            }

            return sites.ToDictionary(p => p.Key, p => new RexDeciderSite(p.Key, p.Value.File ?? "", p.Value.Reads.ToImmutableArray(), called.Contains(p.Key)));
        }

        /// <summary>
        /// Finds each type whose equality the compiler wrote and that compares Rex nodes, a record holding one, a record
        /// holding such a record in turn, and records it in <see cref="Names.Equal"/>.
        /// </summary>
        static void Records(MetadataReader md, PEReader pe, Names names)
        {
            var equalities = md.TypeDefinitions
                .SelectMany(t => md.GetTypeDefinition(t).GetMethods().Select(m => (Type: t, Method: md.GetMethodDefinition(m))))
                .Where(p => md.GetString(p.Method.Name) == "Equals" && p.Method.RelativeVirtualAddress != 0 && IsCompilerGenerated(md, p.Method))
                .ToList();

            for (var count = -1; count != names.Equal.Count;)
            {
                count = names.Equal.Count;
                foreach (var (type, method) in equalities)
                {
                    var key = names.Full.GetTypeFromDefinition(md, type, 0);
                    if (names.Equal.ContainsKey(key))
                        continue;
                    var read = Steps(md, pe.GetMethodBody(method.RelativeVirtualAddress), type, method, names, new RexDeciderMember(key, "Equals"))
                        .Select(s => names.EqualityRead(s.Token, s.Code, s.Stack))
                        .FirstOrDefault(r => r is not null);
                    if (read is not null)
                        names.Equal[key] = read;
                }
            }
        }

        /// <summary>Whether the compiler wrote a method beside the source's: a record's printing and equality, an auto-property's accessor.</summary>
        static bool IsCompilerGenerated(MetadataReader md, MethodDefinition method) =>
            method.GetCustomAttributes().Any(a => AttributeTypeName(md, md.GetCustomAttribute(a).Constructor) == "CompilerGeneratedAttribute");

        /// <summary>The adapter's own Rex visitors: each type whose bases or interfaces reach one of Calcite's <see cref="Walkers"/>.</summary>
        static IReadOnlySet<TypeDefinitionHandle> Visitors(MetadataReader md)
        {
            bool Walks(EntityHandle handle)
            {
                switch (handle.Kind)
                {
                    case HandleKind.TypeReference:
                        {
                            var reference = md.GetTypeReference((TypeReferenceHandle)handle);
                            var name = md.GetString(reference.Name);
                            var tick = name.IndexOf('`');
                            return md.GetString(reference.Namespace) == Rex && Walkers.Contains(tick < 0 ? name : name.Substring(0, tick));
                        }
                    case HandleKind.TypeDefinition:
                        {
                            var definition = md.GetTypeDefinition((TypeDefinitionHandle)handle);
                            return (definition.BaseType.IsNil == false && Walks(definition.BaseType))
                                || definition.GetInterfaceImplementations().Any(i => Walks(md.GetInterfaceImplementation(i).Interface));
                        }
                    case HandleKind.TypeSpecification:
                        {
                            var blob = md.GetBlobReader(md.GetTypeSpecification((TypeSpecificationHandle)handle).Signature);
                            if (blob.ReadSignatureTypeCode() != SignatureTypeCode.GenericTypeInstance)
                                return false;
                            blob.ReadSignatureTypeCode();
                            return Walks(blob.ReadTypeHandle());
                        }
                    default:
                        return false;
                }
            }

            return md.TypeDefinitions.Where(h => Walks(h)).ToHashSet();
        }

        /// <summary>
        /// The member a method is read as: itself, or for a compiler-generated method or a state machine's, the member that
        /// declares it; <see langword="null"/> for a generated type's own plumbing, which declares nothing.
        /// </summary>
        internal static RexDeciderMember? MemberOf(MetadataReader md, TypeDefinitionHandle typeHandle, MethodDefinitionHandle methodHandle, IReadOnlyDictionary<TypeDefinitionHandle, RexDeciderMember> machines)
        {
            var name = md.GetString(md.GetMethodDefinition(methodHandle).Name);
            var owner = typeHandle;
            while (true)
            {
                if (machines.TryGetValue(owner, out var machine))
                    return machine;
                var type = md.GetTypeDefinition(owner);
                if (!md.GetString(type.Name).StartsWith('<'))
                    break;
                var outer = type.GetDeclaringType();
                if (outer.IsNil)
                    return null;
                owner = outer;
            }

            if (name.StartsWith('<'))
            {
                var end = name.IndexOf('>');
                if (end < 1)
                    return null;
                name = name.Substring(1, end - 1);
            }
            else if (owner != typeHandle)
                return null; // a display class's constructor or a generated type's own member

            return new RexDeciderMember(TypeKey(md, owner), Property(name));
        }

        /// <summary>A property's accessor read as the property.</summary>
        static string Property(string name) =>
            name.StartsWith("get_", StringComparison.Ordinal) || name.StartsWith("set_", StringComparison.Ordinal) ? name.Substring(4) : name;

        /// <summary>A type's key: its namespace past <see cref="Root"/>, and its declaring types joined by <c>+</c>.</summary>
        static string TypeKey(MetadataReader md, TypeDefinitionHandle handle)
        {
            var type = md.GetTypeDefinition(handle);
            var name = md.GetString(type.Name);
            var outer = type.GetDeclaringType();
            if (!outer.IsNil)
                return TypeKey(md, outer) + "+" + name;
            var ns = md.GetString(type.Namespace);
            var full = ns.Length == 0 ? name : ns + "." + name;
            return full.StartsWith(Root, StringComparison.Ordinal) ? full.Substring(Root.Length) : full;
        }

        /// <summary>
        /// Each iterator's and async method's state machine type, mapped to the method whose
        /// <c>IteratorStateMachineAttribute</c> or <c>AsyncStateMachineAttribute</c> names it.
        /// </summary>
        internal static IReadOnlyDictionary<TypeDefinitionHandle, RexDeciderMember> StateMachines(MetadataReader md)
        {
            var byName = new Dictionary<string, TypeDefinitionHandle>(StringComparer.Ordinal);
            foreach (var handle in md.TypeDefinitions)
                byName[SerializedName(md, handle)] = handle;

            var machines = new Dictionary<TypeDefinitionHandle, RexDeciderMember>();
            foreach (var typeHandle in md.TypeDefinitions)
                foreach (var methodHandle in md.GetTypeDefinition(typeHandle).GetMethods())
                    foreach (var attributeHandle in md.GetMethodDefinition(methodHandle).GetCustomAttributes())
                    {
                        var attribute = md.GetCustomAttribute(attributeHandle);
                        var attributeType = AttributeTypeName(md, attribute.Constructor);
                        if (attributeType is not ("IteratorStateMachineAttribute" or "AsyncStateMachineAttribute" or "AsyncIteratorStateMachineAttribute"))
                            continue;
                        // The value is the prolog and the one fixed argument, a type serialized as its name.
                        var value = md.GetBlobReader(attribute.Value);
                        if (value.ReadUInt16() != 1)
                            continue;
                        var machine = value.ReadSerializedString();
                        if (machine != null && byName.TryGetValue(machine, out var machineType))
                        {
                            var member = MemberOf(md, typeHandle, methodHandle, machines);
                            if (member != null)
                                machines[machineType] = member.Value;
                        }
                    }
            return machines;
        }

        /// <summary>A type definition's name as a custom attribute serializes it: nested types joined by <c>+</c>.</summary>
        static string SerializedName(MetadataReader md, TypeDefinitionHandle handle)
        {
            var type = md.GetTypeDefinition(handle);
            var outer = type.GetDeclaringType();
            if (!outer.IsNil)
                return SerializedName(md, outer) + "+" + md.GetString(type.Name);
            var ns = md.GetString(type.Namespace);
            return ns.Length == 0 ? md.GetString(type.Name) : ns + "." + md.GetString(type.Name);
        }

        /// <summary>The simple name of a custom attribute's type.</summary>
        static string? AttributeTypeName(MetadataReader md, EntityHandle constructor)
        {
            EntityHandle parent;
            if (constructor.Kind == HandleKind.MemberReference)
                parent = md.GetMemberReference((MemberReferenceHandle)constructor).Parent;
            else if (constructor.Kind == HandleKind.MethodDefinition)
                parent = md.GetMethodDefinition((MethodDefinitionHandle)constructor).GetDeclaringType();
            else
                return null;
            return parent.Kind switch
            {
                HandleKind.TypeReference => md.GetString(md.GetTypeReference((TypeReferenceHandle)parent).Name),
                HandleKind.TypeDefinition => md.GetString(md.GetTypeDefinition((TypeDefinitionHandle)parent).Name),
                _ => null,
            };
        }

        /// <summary>The source file each method's first sequence point is in, read from the portable PDB beside the assembly.</summary>
        static IReadOnlyDictionary<MethodDefinitionHandle, string> Files(string path)
        {
            var files = new Dictionary<MethodDefinitionHandle, string>();
            var pdb = Path.ChangeExtension(path, ".pdb");
            if (!File.Exists(pdb))
                return files;
            using var stream = File.OpenRead(pdb);
            using var provider = MetadataReaderProvider.FromPortablePdbStream(stream);
            var reader = provider.GetMetadataReader();
            foreach (var handle in reader.MethodDebugInformation)
            {
                var info = reader.GetMethodDebugInformation(handle);
                var document = info.Document;
                if (document.IsNil)
                {
                    var first = info.GetSequencePoints().FirstOrDefault();
                    document = first.Document;
                }
                if (document.IsNil)
                    continue;
                var name = reader.GetString(reader.GetDocument(document).Name).Replace('\\', '/');
                var at = name.IndexOf("/src/Apache.Calcite.Cosmos.Adapter/", StringComparison.Ordinal);
                files[MetadataTokens.MethodDefinitionHandle(MetadataTokens.GetRowNumber(handle))] = at < 0 ? name : name.Substring(at + "/src/Apache.Calcite.Cosmos.Adapter/".Length);
            }
            return files;
        }

        /// <summary>One instruction of a body: its opcode, its token, and the static type of each value on the stack before it.</summary>
        readonly record struct Step(ILOpCode Code, EntityHandle Token, string[] Stack);

        /// <summary>
        /// Reads a body's instructions in order, with the static type of each value on the evaluation stack before each: a
        /// value an argument, a local, a field, a call, a cast or an allocation pushes is typed as its signature or token
        /// states, and any other as <c>?</c>. A branch's target is entered with the stack the branch left, a handler with
        /// its exception, and an instruction no instruction falls into with the stack a branch left there or none.
        /// </summary>
        /// <exception cref="InvalidOperationException">Where the stack cannot be what the instructions take, which would mistype a value.</exception>
        static IReadOnlyList<Step> Steps(MetadataReader md, MethodBodyBlock body, TypeDefinitionHandle typeHandle, MethodDefinition method, Names names, RexDeciderMember member)
        {
            var signature = method.DecodeSignature(names.Full, null);
            var arguments = new List<string>();
            if (signature.Header.IsInstance)
                arguments.Add(names.Full.GetTypeFromDefinition(md, typeHandle, 0));
            arguments.AddRange(signature.ParameterTypes);
            var locals = body.LocalSignature.IsNil ? ImmutableArray<string>.Empty : md.GetStandaloneSignature(body.LocalSignature).DecodeLocalSignature(names.Full, null);

            var entries = new Dictionary<int, List<string>>();
            foreach (var region in body.ExceptionRegions)
            {
                entries[region.HandlerOffset] = region.Kind switch
                {
                    ExceptionRegionKind.Catch => [names.TypeString(region.CatchType)],
                    ExceptionRegionKind.Filter => ["System.Object"],
                    _ => [],
                };
                if (region.Kind == ExceptionRegionKind.Filter)
                    entries[region.FilterOffset] = ["System.Object"];
            }

            var steps = new List<Step>();
            var il = body.GetILReader();
            List<string>? stack = [];
            while (il.RemainingBytes > 0)
            {
                var offset = il.Offset;
                if (stack is null)
                    stack = entries.TryGetValue(offset, out var entry) ? [.. entry] : [];
                else if (entries.TryGetValue(offset, out var left) && left.Count != stack.Count)
                    throw new InvalidOperationException($"{member}: {stack.Count} values on the stack at IL_{offset:x4}, where a branch left {left.Count}");

                var first = il.ReadByte();
                var value = first == 0xFE ? (ushort)(0xFE00 | il.ReadByte()) : first;
                var opcode = Codes[value];
                var code = (ILOpCode)value;
                var token = default(EntityHandle);
                var index = 0;
                int[] targets = [];
                switch (opcode.OperandType)
                {
                    case System.Reflection.Emit.OperandType.ShortInlineBrTarget:
                        {
                            var delta = il.ReadSByte();
                            targets = [il.Offset + delta];
                            break;
                        }
                    case System.Reflection.Emit.OperandType.InlineBrTarget:
                        {
                            var delta = il.ReadInt32();
                            targets = [il.Offset + delta];
                            break;
                        }
                    case System.Reflection.Emit.OperandType.InlineSwitch:
                        {
                            var deltas = new int[il.ReadInt32()];
                            for (var i = 0; i < deltas.Length; i++)
                                deltas[i] = il.ReadInt32();
                            var next = il.Offset;
                            targets = Array.ConvertAll(deltas, d => next + d);
                            break;
                        }
                    case System.Reflection.Emit.OperandType.ShortInlineVar:
                        index = il.ReadByte();
                        break;
                    case System.Reflection.Emit.OperandType.InlineVar:
                        index = il.ReadUInt16();
                        break;
                    case System.Reflection.Emit.OperandType.ShortInlineI:
                        il.ReadSByte();
                        break;
                    case System.Reflection.Emit.OperandType.InlineI:
                    case System.Reflection.Emit.OperandType.ShortInlineR:
                    case System.Reflection.Emit.OperandType.InlineString:
                        il.ReadInt32();
                        break;
                    case System.Reflection.Emit.OperandType.InlineI8:
                    case System.Reflection.Emit.OperandType.InlineR:
                        il.ReadInt64();
                        break;
                    case System.Reflection.Emit.OperandType.InlineMethod:
                    case System.Reflection.Emit.OperandType.InlineField:
                    case System.Reflection.Emit.OperandType.InlineType:
                    case System.Reflection.Emit.OperandType.InlineTok:
                    case System.Reflection.Emit.OperandType.InlineSig:
                        token = MetadataTokens.EntityHandle(il.ReadInt32());
                        break;
                }

                steps.Add(new Step(code, token, [.. stack]));

                // What the instruction takes off the stack and puts on it.
                var popped = new List<string>();
                void Pop(int count)
                {
                    if (count > stack!.Count)
                        throw new InvalidOperationException($"{member}: {code} at IL_{offset:x4} takes {count} values from a stack of {stack.Count}");
                    popped.AddRange(stack.GetRange(stack.Count - count, count));
                    stack.RemoveRange(stack.Count - count, count);
                }

                switch (code)
                {
                    case ILOpCode.Call:
                    case ILOpCode.Callvirt:
                    case ILOpCode.Newobj:
                        {
                            var (result, parameters, instance, declaring) = names.Invoked(token);
                            Pop(parameters + (instance && code != ILOpCode.Newobj ? 1 : 0));
                            if (code == ILOpCode.Newobj)
                                stack.Add(declaring);
                            else if (result != "System.Void")
                                stack.Add(result);
                            break;
                        }
                    case ILOpCode.Calli:
                        {
                            var called = md.GetStandaloneSignature((StandaloneSignatureHandle)token).DecodeMethodSignature(names.Full, null);
                            Pop(called.ParameterTypes.Length + 1 + (called.Header.IsInstance ? 1 : 0));
                            if (called.ReturnType != "System.Void")
                                stack.Add(called.ReturnType);
                            break;
                        }
                    case ILOpCode.Ret:
                        Pop(signature.ReturnType == "System.Void" ? 0 : 1);
                        if (stack.Count != 0)
                            throw new InvalidOperationException($"{member}: {stack.Count} values left on the stack at the return at IL_{offset:x4}");
                        break;
                    case ILOpCode.Dup:
                        Pop(1);
                        stack.Add(popped[0]);
                        stack.Add(popped[0]);
                        break;
                    case ILOpCode.Leave:
                    case ILOpCode.Leave_s:
                        stack.Clear();
                        break;
                    default:
                        {
                            Pop(Pops(opcode.StackBehaviourPop));
                            var pushes = opcode.StackBehaviourPush switch
                            {
                                System.Reflection.Emit.StackBehaviour.Push0 => 0,
                                System.Reflection.Emit.StackBehaviour.Push1_push1 => 2,
                                _ => 1,
                            };
                            for (var i = 0; i < pushes; i++)
                                stack.Add(code switch
                                {
                                    ILOpCode.Ldarg_0 or ILOpCode.Ldarg_1 or ILOpCode.Ldarg_2 or ILOpCode.Ldarg_3 => arguments[code - ILOpCode.Ldarg_0],
                                    ILOpCode.Ldarg_s or ILOpCode.Ldarg => arguments[index],
                                    ILOpCode.Ldloc_0 or ILOpCode.Ldloc_1 or ILOpCode.Ldloc_2 or ILOpCode.Ldloc_3 => locals[code - ILOpCode.Ldloc_0],
                                    ILOpCode.Ldloc_s or ILOpCode.Ldloc => locals[index],
                                    ILOpCode.Ldfld or ILOpCode.Ldsfld => names.FieldType(token),
                                    ILOpCode.Castclass or ILOpCode.Isinst or ILOpCode.Unbox_any or ILOpCode.Box or ILOpCode.Ldelem => names.TypeString(token),
                                    ILOpCode.Ldelem_ref => popped[0].EndsWith("[]", StringComparison.Ordinal) ? popped[0].Substring(0, popped[0].Length - 2) : "?",
                                    ILOpCode.Ldstr => "System.String",
                                    ILOpCode.Ldnull => "null",
                                    _ => "?",
                                });
                            break;
                        }
                }

                // Where control goes next.
                foreach (var target in targets)
                    entries.TryAdd(target, [.. stack]);
                if (opcode.FlowControl is System.Reflection.Emit.FlowControl.Branch or System.Reflection.Emit.FlowControl.Return or System.Reflection.Emit.FlowControl.Throw)
                    stack = null;
            }

            return steps;
        }

        /// <summary>How many values an instruction of a fixed stack behaviour takes.</summary>
        static int Pops(System.Reflection.Emit.StackBehaviour behaviour) => behaviour switch
        {
            System.Reflection.Emit.StackBehaviour.Pop0 => 0,
            System.Reflection.Emit.StackBehaviour.Pop1 or System.Reflection.Emit.StackBehaviour.Popi or System.Reflection.Emit.StackBehaviour.Popref => 1,
            System.Reflection.Emit.StackBehaviour.Pop1_pop1 or System.Reflection.Emit.StackBehaviour.Popi_pop1 or System.Reflection.Emit.StackBehaviour.Popi_popi
                or System.Reflection.Emit.StackBehaviour.Popi_popi8 or System.Reflection.Emit.StackBehaviour.Popi_popr4 or System.Reflection.Emit.StackBehaviour.Popi_popr8
                or System.Reflection.Emit.StackBehaviour.Popref_pop1 or System.Reflection.Emit.StackBehaviour.Popref_popi => 2,
            System.Reflection.Emit.StackBehaviour.Popi_popi_popi or System.Reflection.Emit.StackBehaviour.Popref_popi_popi or System.Reflection.Emit.StackBehaviour.Popref_popi_popi8
                or System.Reflection.Emit.StackBehaviour.Popref_popi_popr4 or System.Reflection.Emit.StackBehaviour.Popref_popi_popr8
                or System.Reflection.Emit.StackBehaviour.Popref_popi_popref or System.Reflection.Emit.StackBehaviour.Popref_popi_pop1 => 3,
            _ => throw new InvalidOperationException($"No fixed count for {behaviour}"),
        };

        /// <summary>A referenced type's namespace and name, its declaring types joined by <c>+</c>.</summary>
        internal readonly record struct TypeName(string Namespace, string Name)
        {
            public override string ToString() => Namespace.Length == 0 ? Name : Namespace + "." + Name;
        }

        /// <summary>Names the targets of the tokens a body holds, and which of them are reads.</summary>
        sealed class Names(MetadataReader md)
        {

            readonly Signatures _signatures = new(arguments: false);

            /// <summary>Decodes a signature's types with a generic instance's arguments.</summary>
            public Signatures Full { get; } = new(arguments: true);

            /// <summary>The type a type token names, a generic instance read as its definition.</summary>
            public TypeName TypeName(EntityHandle handle)
            {
                switch (handle.Kind)
                {
                    case HandleKind.TypeReference:
                        {
                            var type = md.GetTypeReference((TypeReferenceHandle)handle);
                            var name = md.GetString(type.Name);
                            if (type.ResolutionScope.Kind == HandleKind.TypeReference)
                            {
                                var outer = TypeName(type.ResolutionScope);
                                return new TypeName(outer.Namespace, outer.Name + "+" + name);
                            }
                            return new TypeName(md.GetString(type.Namespace), name);
                        }
                    case HandleKind.TypeDefinition:
                        {
                            var type = md.GetTypeDefinition((TypeDefinitionHandle)handle);
                            var outer = type.GetDeclaringType();
                            if (!outer.IsNil)
                            {
                                var o = TypeName(outer);
                                return new TypeName(o.Namespace, o.Name + "+" + md.GetString(type.Name));
                            }
                            return new TypeName(md.GetString(type.Namespace), md.GetString(type.Name));
                        }
                    case HandleKind.TypeSpecification:
                        {
                            var spec = md.GetTypeSpecification((TypeSpecificationHandle)handle);
                            var decoded = spec.DecodeSignature(_signatures, null);
                            var dot = decoded.LastIndexOf('.');
                            return dot < 0 ? new TypeName("", decoded) : new TypeName(decoded.Substring(0, dot), decoded.Substring(dot + 1));
                        }
                    default:
                        return new TypeName("", "");
                }
            }

            /// <summary>The adapter's own member a method token names, read through a generic instance or a generated method.</summary>
            public RexDeciderMember? Own(EntityHandle handle, IReadOnlyDictionary<TypeDefinitionHandle, RexDeciderMember> machines)
            {
                if (handle.Kind == HandleKind.MethodSpecification)
                    handle = md.GetMethodSpecification((MethodSpecificationHandle)handle).Method;
                if (handle.Kind == HandleKind.MethodDefinition)
                {
                    var method = (MethodDefinitionHandle)handle;
                    return MemberOf(md, md.GetMethodDefinition(method).GetDeclaringType(), method, machines);
                }
                if (handle.Kind != HandleKind.MemberReference)
                    return null;
                var reference = md.GetMemberReference((MemberReferenceHandle)handle);
                if (reference.Parent.Kind != HandleKind.TypeSpecification)
                    return null;
                var blob = md.GetBlobReader(md.GetTypeSpecification((TypeSpecificationHandle)reference.Parent).Signature);
                if (blob.ReadSignatureTypeCode() != SignatureTypeCode.GenericTypeInstance)
                    return null;
                blob.ReadSignatureTypeCode();
                var generic = blob.ReadTypeHandle();
                if (generic.Kind != HandleKind.TypeDefinition)
                    return null;
                var name = md.GetString(reference.Name);
                return name.StartsWith('<') ? null : new RexDeciderMember(TypeKey(md, (TypeDefinitionHandle)generic), Property(name));
            }

            /// <summary>The read a call of a method token is, or <see langword="null"/>.</summary>
            public string? MethodRead(EntityHandle handle, ILOpCode code)
            {
                if (handle.Kind == HandleKind.MethodSpecification)
                    handle = md.GetMethodSpecification((MethodSpecificationHandle)handle).Method;
                if (handle.Kind != HandleKind.MemberReference)
                    return null;
                var reference = md.GetMemberReference((MemberReferenceHandle)handle);
                var parent = TypeName(reference.Parent);
                var name = md.GetString(reference.Name);
                if (code == ILOpCode.Newobj)
                    return parent.Name == "DelegatePredicate`1" ? "decision: admission predicate" : null;
                if (code is ILOpCode.Ldftn or ILOpCode.Ldvirtftn)
                    return null;
                if (reference.GetKind() != MemberReferenceKind.Method)
                    return null;
                return Read(parent, name, () =>
                {
                    var signature = reference.DecodeMethodSignature(_signatures, null);
                    return (signature.ReturnType, signature.ParameterTypes);
                }, method: true);
            }

            /// <summary>The class test a call of LINQ's <c>OfType</c> over a Rex type is, or <see langword="null"/>.</summary>
            public string? ClassTest(EntityHandle handle)
            {
                if (handle.Kind != HandleKind.MethodSpecification)
                    return null;
                var specification = md.GetMethodSpecification((MethodSpecificationHandle)handle);
                if (specification.Method.Kind != HandleKind.MemberReference)
                    return null;
                var reference = md.GetMemberReference((MemberReferenceHandle)specification.Method);
                if (md.GetString(reference.Name) != "OfType" || TypeString(reference.Parent) != "System.Linq.Enumerable")
                    return null;
                var tested = specification.DecodeSignature(Full, null).FirstOrDefault() ?? "";
                return tested.StartsWith(Rex + ".", StringComparison.Ordinal) ? "is " + Simple(tested) : null;
            }

            /// <summary>A type token's type, its generic arguments included.</summary>
            public string TypeString(EntityHandle handle) => handle.Kind switch
            {
                HandleKind.TypeReference => Full.GetTypeFromReference(md, (TypeReferenceHandle)handle, 0),
                HandleKind.TypeDefinition => Full.GetTypeFromDefinition(md, (TypeDefinitionHandle)handle, 0),
                HandleKind.TypeSpecification => md.GetTypeSpecification((TypeSpecificationHandle)handle).DecodeSignature(Full, null),
                _ => "?",
            };

            /// <summary>The arguments of a generic instance a type token names; none for any other type.</summary>
            ImmutableArray<string> TypeArguments(EntityHandle handle)
            {
                if (handle.Kind != HandleKind.TypeSpecification)
                    return ImmutableArray<string>.Empty;
                var blob = md.GetBlobReader(md.GetTypeSpecification((TypeSpecificationHandle)handle).Signature);
                if (blob.ReadSignatureTypeCode() != SignatureTypeCode.GenericTypeInstance)
                    return ImmutableArray<string>.Empty;
                blob.ReadSignatureTypeCode();
                blob.ReadTypeHandle();
                var decoder = new SignatureDecoder<string, object?>(Full, md, null);
                var count = blob.ReadCompressedInteger();
                var arguments = ImmutableArray.CreateBuilder<string>(count);
                for (var i = 0; i < count; i++)
                    arguments.Add(decoder.DecodeType(ref blob));
                return arguments.MoveToImmutable();
            }

            /// <summary>A type a signature states, its type parameters read as the instance's and the method's arguments.</summary>
            static string Substituted(string type, ImmutableArray<string> typeArguments, ImmutableArray<string> methodArguments)
            {
                if (type.StartsWith("!!", StringComparison.Ordinal) && int.TryParse(type.AsSpan(2), out var m) && m < methodArguments.Length)
                    return methodArguments[m];
                if (type.StartsWith('!') && int.TryParse(type.AsSpan(1), out var t) && t < typeArguments.Length)
                    return typeArguments[t];
                return type;
            }

            /// <summary>
            /// What a method token invokes: its result's type, how many parameters it takes, whether it takes an instance, and
            /// the type it is declared on.
            /// </summary>
            public (string Result, int Parameters, bool Instance, string Declaring) Invoked(EntityHandle handle)
            {
                var methodArguments = ImmutableArray<string>.Empty;
                if (handle.Kind == HandleKind.MethodSpecification)
                {
                    var specification = md.GetMethodSpecification((MethodSpecificationHandle)handle);
                    methodArguments = specification.DecodeSignature(Full, null);
                    handle = specification.Method;
                }
                if (handle.Kind == HandleKind.MethodDefinition)
                {
                    var definition = md.GetMethodDefinition((MethodDefinitionHandle)handle);
                    var signature = definition.DecodeSignature(Full, null);
                    return (Substituted(signature.ReturnType, ImmutableArray<string>.Empty, methodArguments), signature.ParameterTypes.Length, signature.Header.IsInstance, TypeString(definition.GetDeclaringType()));
                }
                var reference = md.GetMemberReference((MemberReferenceHandle)handle);
                var called = reference.DecodeMethodSignature(Full, null);
                return (Substituted(called.ReturnType, TypeArguments(reference.Parent), methodArguments), called.ParameterTypes.Length, called.Header.IsInstance, TypeString(reference.Parent));
            }

            /// <summary>A field token's type.</summary>
            public string FieldType(EntityHandle handle)
            {
                if (handle.Kind == HandleKind.FieldDefinition)
                    return md.GetFieldDefinition((FieldDefinitionHandle)handle).DecodeSignature(Full, null);
                var reference = md.GetMemberReference((MemberReferenceHandle)handle);
                return Substituted(reference.DecodeFieldSignature(Full, null), TypeArguments(reference.Parent), ImmutableArray<string>.Empty);
            }

            /// <summary>
            /// The adapter's types whose equality the compiler wrote over members that hold Rex nodes, a record's, each with
            /// the read that equality is.
            /// </summary>
            public Dictionary<string, string> Equal { get; } = new(StringComparer.Ordinal);

            /// <summary>The read comparing two values of a type is, where it compares Rex nodes or types, or <see langword="null"/>.</summary>
            string? Compared(string type)
            {
                var at = type.IndexOf(Rex + ".", StringComparison.Ordinal);
                if (at < 0)
                    at = type.IndexOf("org.apache.calcite.rel.type.", StringComparison.Ordinal);
                if (at >= 0)
                    return Simple(type.Substring(at)) + ".equals";
                foreach (var (equal, read) in Equal)
                    if (type.Contains(equal, StringComparison.Ordinal))
                        return read;
                return null;
            }

            /// <summary>
            /// The read an equality is, of Rex nodes or of types, or <see langword="null"/>: a call of <c>Equals</c>, Java's
            /// <c>equals</c> or <c>Objects.equals</c> with a side statically of a Rex type or a <c>RelDataType</c>, named by that
            /// side's type; an operation of a collection or of LINQ that compares a key or an element of a Rex type with
            /// others, named by the Rex type the key is or holds; and either over a record whose equality compares one.
            /// </summary>
            /// <param name="handle">The method token.</param>
            /// <param name="code">The instruction.</param>
            /// <param name="stack">The static types on the stack before it.</param>
            public string? EqualityRead(EntityHandle handle, ILOpCode code, string[] stack)
            {
                if (code is not (ILOpCode.Call or ILOpCode.Callvirt or ILOpCode.Newobj))
                    return null;

                var methodArguments = ImmutableArray<string>.Empty;
                var method = handle;
                if (method.Kind == HandleKind.MethodSpecification)
                {
                    var specification = md.GetMethodSpecification((MethodSpecificationHandle)method);
                    methodArguments = specification.DecodeSignature(Full, null);
                    method = specification.Method;
                }

                var (_, parameters, instance, declaring) = Invoked(handle);
                var operands = stack.AsSpan(Math.Max(0, stack.Length - parameters - (instance && code != ILOpCode.Newobj ? 1 : 0)));

                // A record's own equality, called as its method or its operator.
                if (method.Kind == HandleKind.MethodDefinition)
                {
                    var name = md.GetString(md.GetMethodDefinition((MethodDefinitionHandle)method).Name);
                    return name is "Equals" or "op_Equality" or "op_Inequality" && Equal.TryGetValue(declaring, out var read) ? read : null;
                }
                if (method.Kind != HandleKind.MemberReference)
                    return null;

                var reference = md.GetMemberReference((MemberReferenceHandle)method);
                var parent = TypeString(reference.Parent);
                var generic = parent.IndexOf('<') is var open and >= 0 ? parent.Substring(0, open) : parent;
                var member = md.GetString(reference.Name);

                if (generic is "System.Object" or "java.lang.Object" or "java.util.Objects" && member is "Equals" or "equals")
                {
                    foreach (var operand in operands)
                        if (Compared(operand) is { } read)
                            return read;
                    return null;
                }

                if (Keyed.Contains(generic))
                {
                    // A keyed collection made from another compares the keys it is given; one made empty, or with a comparer
                    // or a capacity alone, compares none.
                    var compares = member == ".ctor"
                        ? reference.DecodeMethodSignature(Full, null).ParameterTypes.Any(t => t.StartsWith("System.Collections.Generic.IEnumerable`1", StringComparison.Ordinal) || t.StartsWith("System.Collections.Generic.IDictionary`2", StringComparison.Ordinal) || t.StartsWith("System.Collections.Generic.IReadOnlyDictionary`2", StringComparison.Ordinal))
                        : KeyedLookups.Contains(member);
                    return compares ? Compared(TypeArguments(reference.Parent).FirstOrDefault() ?? "") : null;
                }

                if (generic.StartsWith("System.Collections.", StringComparison.Ordinal) && SequenceLookups.Contains(member) && code != ILOpCode.Newobj)
                    return Compared(TypeArguments(reference.Parent).FirstOrDefault() ?? "");

                if (generic is "System.Linq.Enumerable" && Linq.TryGetValue(member, out var position) && position < methodArguments.Length)
                    return Compared(methodArguments[position]);

                if (generic is "System.Collections.Generic.CollectionExtensions" or "System.Array" or "System.MemoryExtensions"
                    && member is "GetValueOrDefault" or "TryAdd" or "Remove" or "IndexOf" or "LastIndexOf" or "Contains" && methodArguments.Length > 0)
                    return Compared(methodArguments[0]);

                // A Java collection erases what it holds, so its argument is typed by the stack: a set's add compares it too.
                if (generic.StartsWith("java.util.", StringComparison.Ordinal) && instance && operands.Length >= 2
                    && (JavaLookups.Contains(member) || (member == "add" && operands[0].Contains("Set", StringComparison.Ordinal))))
                    return Compared(operands[1]);

                return null;
            }

            /// <summary>A type's simple name, past its namespace and without its arguments.</summary>
            static string Simple(string type)
            {
                var end = type.IndexOfAny(['<', ',', '>', '[']);
                var name = end < 0 ? type : type.Substring(0, end);
                return name.Substring(name.LastIndexOf('.') + 1);
            }

            /// <summary>
            /// The read of a visitor's flag a call of a property's getter or a load of a field is, or <see langword="null"/>:
            /// one declared by one of the adapter's own Rex visitors, made outside it, giving a value.
            /// </summary>
            public string? VisitorRead(EntityHandle handle, ILOpCode code, IReadOnlySet<TypeDefinitionHandle> visitors, RexDeciderMember member)
            {
                TypeDefinitionHandle declaring;
                string name, type;
                if (code is ILOpCode.Call or ILOpCode.Callvirt && handle.Kind == HandleKind.MethodDefinition)
                {
                    var definition = md.GetMethodDefinition((MethodDefinitionHandle)handle);
                    name = md.GetString(definition.Name);
                    if (name.StartsWith("get_", StringComparison.Ordinal) == false)
                        return null;
                    name = name.Substring(4);
                    declaring = definition.GetDeclaringType();
                    type = definition.DecodeSignature(Full, null).ReturnType;
                }
                else if (code is ILOpCode.Ldfld or ILOpCode.Ldsfld && handle.Kind == HandleKind.FieldDefinition)
                {
                    var definition = md.GetFieldDefinition((FieldDefinitionHandle)handle);
                    name = md.GetString(definition.Name);
                    declaring = definition.GetDeclaringType();
                    type = definition.DecodeSignature(Full, null);
                }
                else
                    return null;

                if (visitors.Contains(declaring) == false || IsValue(type) == false)
                    return null;
                var key = TypeKey(md, declaring);
                if (member.Type == key || member.Type.StartsWith(key + "+", StringComparison.Ordinal))
                    return null;
                return "visitor: " + md.GetString(md.GetTypeDefinition(declaring).Name) + "." + name;
            }

            /// <summary>The read a load of a field token is, or <see langword="null"/>.</summary>
            public string? FieldRead(EntityHandle handle)
            {
                if (handle.Kind != HandleKind.MemberReference)
                    return null;
                var reference = md.GetMemberReference((MemberReferenceHandle)handle);
                if (reference.GetKind() != MemberReferenceKind.Field)
                    return null;
                return Read(TypeName(reference.Parent), md.GetString(reference.Name), () => (reference.DecodeFieldSignature(_signatures, null), ImmutableArray<string>.Empty), method: false);
            }

            /// <summary>
            /// The read a member of <paramref name="parent"/> named <paramref name="name"/> is, or <see langword="null"/>;
            /// <paramref name="signature"/> gives its result's type and its parameters' types, a field's type its result.
            /// </summary>
            static string? Read(TypeName parent, string name, Func<(string Result, ImmutableArray<string> Parameters)> signature, bool method)
            {
                if (!parent.Namespace.StartsWith(Calcite, StringComparison.Ordinal))
                    return null;
                // A Java field the class library exposes as a property is read as the field.
                if (method && name.StartsWith("get_", StringComparison.Ordinal))
                    name = name.Substring(4);
                var at = parent.Name + "." + name;
                if (parent.Namespace == Rex)
                {
                    // Generics are erased, so a visitor's result is an object, which is the visitor's to read.
                    if (Builders.Contains(parent.Name) || name == "accept" || name.StartsWith("visit", StringComparison.Ordinal))
                        return null;
                    return IsValue(signature().Result) ? at : null;
                }
                if (parent.Name == "AggregateCall" && AggregateReads.Contains(name))
                    return at;
                if (PlanReads.Contains(name) || DeclaredPlanReads.Contains(at))
                    return at;
                if (method && parent.Namespace is "org.apache.calcite.rel.type" or "org.apache.calcite.sql.type")
                {
                    if (TypeReads.Contains(name))
                        return at;
                    if (parent.Name == "SqlTypeUtil" && signature().Result == "System.Boolean")
                        return at;
                }
                if (method)
                {
                    // A question Calcite answers about a node, Strong's policy and the inputs a node reads among them.
                    var (result, parameters) = signature();
                    if (parameters.Any(p => p.StartsWith(Rex + ".", StringComparison.Ordinal)) && IsValue(result) && !Structure.Any(s => result.StartsWith(s, StringComparison.Ordinal)))
                        return at;
                }
                return null;
            }

            /// <summary>
            /// Whether a result is a value: anything but nothing, a Rex type, or a collection, whose elements a member walks
            /// rather than decides on.
            /// </summary>
            static bool IsValue(string type) =>
                type != "System.Void" && !type.StartsWith(Rex + ".", StringComparison.Ordinal) && !Collections.Any(c => type.StartsWith(c, StringComparison.Ordinal));

        }

        /// <summary>
        /// Decodes a signature's types as their full names, a generic instance as its definition's, or with its arguments
        /// where <paramref name="arguments"/> says so.
        /// </summary>
        sealed class Signatures(bool arguments) : ISignatureTypeProvider<string, object?>
        {
            public string GetArrayType(string elementType, ArrayShape shape) => elementType + "[]";
            public string GetByReferenceType(string elementType) => elementType + "&";
            public string GetFunctionPointerType(MethodSignature<string> signature) => "fnptr";
            public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments) =>
                arguments ? genericType + "<" + string.Join(",", typeArguments) + ">" : genericType;
            public string GetGenericMethodParameter(object? genericContext, int index) => "!!" + index;
            public string GetGenericTypeParameter(object? genericContext, int index) => "!" + index;
            public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => unmodifiedType;
            public string GetPinnedType(string elementType) => elementType;
            public string GetPointerType(string elementType) => elementType + "*";
            public string GetPrimitiveType(PrimitiveTypeCode typeCode) => "System." + typeCode;
            public string GetSZArrayType(string elementType) => elementType + "[]";
            public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
            {
                var type = reader.GetTypeDefinition(handle);
                var outer = type.GetDeclaringType();
                if (outer.IsNil == false)
                    return GetTypeFromDefinition(reader, outer, rawTypeKind) + "+" + reader.GetString(type.Name);
                return reader.GetString(type.Namespace) + "." + reader.GetString(type.Name);
            }
            public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
            {
                var type = reader.GetTypeReference(handle);
                if (type.ResolutionScope.Kind == HandleKind.TypeReference)
                    return GetTypeFromReference(reader, (TypeReferenceHandle)type.ResolutionScope, rawTypeKind) + "+" + reader.GetString(type.Name);
                return reader.GetString(type.Namespace) + "." + reader.GetString(type.Name);
            }
            public string GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) =>
                reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);
        }

    }

}
