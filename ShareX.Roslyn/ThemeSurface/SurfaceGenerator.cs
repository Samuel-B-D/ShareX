namespace ShareX.Roslyn.ThemeSurface;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

/// <summary>
/// Compiles ShareX's theme surface into the host side of the theme DLLs' ABI. A theme DLL makes Avalonia objects in ShareX's
/// runtime through a table of generic operations (Theming/ThemeHost.cs) that take ids; this generator makes what the ids
/// mean, from what ShareX itself uses and nothing else, never from a theme: <c>ShareX.AvaloniaUI.Theming.ThemeSurface</c>, switches
/// from an id to what it is (a type, an object made by its parameterless constructor, an Avalonia property, a CLR
/// member set or collection added to, an enum value, a constructor called with numbers, a static read, an array, a
/// binding path's property, a method bound as a command), reflection-free, and <c>ThemeSurfaceMap</c>, the entries as
/// one constant string and their hash, which the theme compiler reads from ShareX's IL at build time (nothing reads it at run
/// time, so Native AOT drops it).
/// <para>
/// The surface is only what ShareX already uses, never widened for a theme, and computed from ShareX alone:
/// <list type="bullet">
/// <item>The types ShareX's own code names (every type symbol its C# refers to, with a type whose member it uses) and its
/// compiled views' XAML (every element, property element, <c>TargetType</c>, <c>x:DataType</c>, <c>{x:Type}</c> and
/// <c>{x:Static}</c>, read from the .axaml files, which are additional files of the build); the types ShareX constructs
/// (<c>new T()</c> in its code, an element in its XAML) can be made by a theme.</item>
/// <item>Their public base types, and the types their controls declare as template parts ([TemplatePart]: what a control's
/// logic needs its template to hold; those can be made too).</item>
/// <item>Of those types: their Avalonia properties (the public static fields: they exist whenever the class does), the enums
/// and value types those properties hold (the value types' constructors from numbers: a Thickness, a Color...), the arrays of
/// those a property takes; and CLR members (setters, collections, statics, binding paths, commands) only when a name ShareX's
/// code or XAML uses is theirs.</item>
/// <item>ShareX's own public views and view models (ShareX.AvaloniaUI.Views, ShareX.AvaloniaUI.ViewModels; its code already), with what the MVVM
/// toolkit's generators add to them (observable properties and relay commands), as types and binding paths.</item>
/// </list>
/// What is obsolete, experimental, private API, or needs reflection or dynamic code is left out. A theme that uses
/// anything else fails its build; the fix is to add to ShareX, on purpose, the control or logic that uses it.
/// </para>
/// <para>
/// An entry's id is a hash of its kind and spec (FNV-1a over the UTF-16 text, moved to the next free value on a collision
/// in the same kind): the same ShareX surface gives the same ids whatever themes exist, so a theme compiled later against it
/// resolves without ShareX changing. A spec is a metadata name (a generic's arguments in angle brackets). Kinds:
/// <c>type</c> T (typeof, and new T() when it has a public parameterless constructor), <c>property</c> T.FieldProperty,
/// <c>member</c> T.Property (set), <c>collection</c> T.Property (added to), <c>items</c> T (the object itself added to),
/// <c>enum</c> T, <c>ctor</c> T(ParameterTypes: numbers, booleans and enums only), <c>static</c> T.Member, <c>array</c> T
/// (an array of T), <c>path</c> T.Property (a compiled binding's CLR property), <c>command</c> T.Method (a method bound as
/// a command).
/// </para>
/// </summary>
[Generator]
public sealed class SurfaceGenerator : IIncrementalGenerator
{
    private static readonly HashSet<string> AvaloniaAssemblies = new(StringComparer.Ordinal)
    {
        "Avalonia.Base", "Avalonia.Controls", "Avalonia.Markup", "Avalonia.Markup.Xaml", "Avalonia.Controls.ColorPicker", "ShareX.Icons",
    };

    private static readonly string[] Kinds = ["type", "new", "property", "member", "collection", "items", "enum", "ctor", "text", "static", "array", "path", "command"];

    // A type's name in the generated code: from the global namespace, nothing to import or to clash.
    private static readonly SymbolDisplayFormat Full = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Included,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes | SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);

    // A collection's item type in a cast: with its nullable annotations (a resource dictionary takes
    // KeyValuePair<object, object?>: a cast without them warns, CS8620).
    private static readonly SymbolDisplayFormat Cast = Full.AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var views = context.AdditionalTextsProvider
            .Where(static file => file.Path.EndsWith(".axaml", StringComparison.OrdinalIgnoreCase))
            .Select(static (file, token) => file.GetText(token)?.ToString() ?? string.Empty)
            .Collect();
        context.RegisterSourceOutput(context.CompilationProvider.Combine(views), static (output, input) => Generate(output, input.Left, input.Right));
    }

    private static void Generate(SourceProductionContext output, Compilation compilation, System.Collections.Immutable.ImmutableArray<string> views)
    {
        // Only ShareX itself has a surface (the theme projects reference this generator for the icons').
        if (compilation.AssemblyName != "ShareX.Avalonia")
        {
            return;
        }

        var surface = new Surface(compilation, views);
        surface.Collect();
        var entries = surface.Entries;
        var all = new StringBuilder(1 << 20);
        foreach (var kind in Kinds)
        {
            var taken = new HashSet<int>();
            foreach (var entry in entries[kind].OrderBy(e => e.Spec, StringComparer.Ordinal))
            {
                var id = unchecked((int)Fnv(kind + " " + entry.Spec));
                while (!taken.Add(id))
                {
                    unchecked
                    {
                        ++id;
                    }
                }

                entry.Id = id;
                all.Append(kind).Append(' ').Append(entry.Spec).Append(' ').Append(id.ToString(CultureInfo.InvariantCulture)).Append('\n');
            }
        }

        var body = new StringBuilder(1 << 21);
        Emit(body, "public static global::System.Type TypeOf(int id) => id switch", entries["type"], static e => e.Arm);
        Emit(body, "public static object New(int id) => id switch", entries["new"], static e => e.Arm);
        Emit(body, "public static global::Avalonia.AvaloniaProperty Property(int id) => id switch", entries["property"], static e => e.Arm);
        EmitStatement(body, "public static void SetMember(int id, object target, object? value)", entries["member"], static e => e.Arm);
        EmitStatement(body, "public static void Add(int id, object target, object? item)", entries["collection"], static e => e.Arm);
        EmitStatement(body, "public static void AddItem(int id, object target, object? item)", entries["items"], static e => e.Arm);
        Emit(body, "public static object Enum(int id, int value) => id switch", entries["enum"], static e => e.Arm);
        Emit(body, "public static object Ctor(int id, double a0, double a1, double a2, double a3, double a4, double a5) => id switch", entries["ctor"], static e => e.Arm);
        Emit(body, "public static object Text(int id, string text) => id switch", entries["text"], static e => e.Arm);
        Emit(body, "public static object? Static(int id) => id switch", entries["static"], static e => e.Arm);
        Emit(body, "public static global::System.Array NewArray(int id, int length) => id switch", entries["array"], static e => e.Arm);
        EmitStatement(body, "public static void ArraySet(int id, global::System.Array array, int index, object? value)", entries["array"], static e => e.Second!);
        Emit(body, "public static global::Avalonia.Data.Core.IPropertyInfo BindingProperty(int id) => id switch", entries["path"], static e => e.Arm);
        Emit(body, "public static global::System.Action<object, object?> BindingCommand(int id) => id switch", entries["command"], static e => e.Arm);
        surface.WriteHolders(body);

        var source = new StringBuilder(body.Length + all.Length + 4096);
        source.AppendLine("// <auto-generated/> by ShareX's SurfaceGenerator: the public surface a theme DLL can make and set in ShareX.");
        source.AppendLine("#nullable enable");
        source.AppendLine("#pragma warning disable CS0618, CS0612, CS0619, CS8600, CS8601, CS8604, CS8605, CS8603, CS8602, CS0109, CS0108, CS0436, AVP1000, AVP1001, AVA3001");
        source.AppendLine("namespace ShareX.AvaloniaUI.Theming;");
        source.AppendLine();
        source.AppendLine("/// <summary>ShareX's theme surface, as the theme compiler reads it from ShareX's IL (never at run time).</summary>");
        source.AppendLine("internal static class ThemeSurfaceMap");
        source.AppendLine("{");
        source.Append("    public const string Entries = ").Append(Literal(all.ToString())).AppendLine(";");
        source.AppendLine();
        source.Append("    public const uint Hash = ").Append(Fnv(all.ToString()).ToString(CultureInfo.InvariantCulture)).AppendLine("u;");
        source.AppendLine("}");
        source.AppendLine();
        source.AppendLine("/// <summary>What the theme DLLs' ids are: the host's side of the surface.</summary>");
        source.AppendLine("internal static partial class ThemeSurface");
        source.AppendLine("{");
        source.AppendLine("    /// <summary>The surface's hash: a theme DLL exports the one it was built against, ShareX refuses another.</summary>");
        source.AppendLine("    public const uint Hash = ThemeSurfaceMap.Hash;");
        source.AppendLine();
        source.Append(body);
        source.AppendLine("    // The rank of an id among a sorted table of them, or -1.");
        source.AppendLine("    private static int Find(global::System.ReadOnlySpan<int> ids, int id)");
        source.AppendLine("    {");
        source.AppendLine("        var low = 0;");
        source.AppendLine("        var high = ids.Length - 1;");
        source.AppendLine("        while (low <= high)");
        source.AppendLine("        {");
        source.AppendLine("            var middle = (low + high) >> 1;");
        source.AppendLine("            var value = ids[middle];");
        source.AppendLine("            if (value == id)");
        source.AppendLine("            {");
        source.AppendLine("                return middle;");
        source.AppendLine("            }");
        source.AppendLine();
        source.AppendLine("            if (value < id)");
        source.AppendLine("            {");
        source.AppendLine("                low = middle + 1;");
        source.AppendLine("            }");
        source.AppendLine("            else");
        source.AppendLine("            {");
        source.AppendLine("                high = middle - 1;");
        source.AppendLine("            }");
        source.AppendLine("        }");
        source.AppendLine();
        source.AppendLine("        return -1;");
        source.AppendLine("    }");
        source.AppendLine();
        source.AppendLine("    private static global::System.Exception Unknown(int id) => new global::System.ArgumentOutOfRangeException(nameof(id), id, \"Not in ShareX's theme surface.\");");
        source.AppendLine("}");
        output.AddSource("ThemeSurface.g.cs", SourceText.From(source.ToString(), Encoding.UTF8));
    }

    // The ids of a method's entries, sorted, as static data: the method finds an id by binary search over them (a few cache
    // lines), then jumps by the entry's rank (a jump table), so a lookup touches little of the method's code and data, not a
    // decision tree spread over all of it.
    private static string IdTable(StringBuilder body, string header, List<Entry> sorted)
    {
        var name = header.Substring(0, header.IndexOf("(int id", StringComparison.Ordinal));
        name = name.Substring(name.LastIndexOf(' ') + 1);
        body.Append("    private static global::System.ReadOnlySpan<int> ").Append(name).Append("Ids => new int[] { ");
        for (var i = 0; i < sorted.Count; ++i)
        {
            body.Append(i == 0 ? string.Empty : ", ").Append(sorted[i].Id.ToString(CultureInfo.InvariantCulture));
        }

        body.AppendLine(" };");
        body.AppendLine();
        return name + "Ids";
    }

    private static void Emit(StringBuilder body, string header, IEnumerable<Entry> entries, Func<Entry, string> arm)
    {
        var sorted = entries.OrderBy(e => e.Id).ToList();
        var table = IdTable(body, header, sorted);
        body.Append("    ").AppendLine(header.Replace("=> id switch", $"=> Find({table}, id) switch"));
        body.AppendLine("    {");
        for (var i = 0; i < sorted.Count; ++i)
        {
            body.Append("        ").Append(i.ToString(CultureInfo.InvariantCulture)).Append(" => ").AppendLine(arm(sorted[i]));
        }

        body.AppendLine("        _ => throw Unknown(id),");
        body.AppendLine("    };");
        body.AppendLine();
    }

    private static void EmitStatement(StringBuilder body, string header, IEnumerable<Entry> entries, Func<Entry, string> statement)
    {
        var sorted = entries.OrderBy(e => e.Id).ToList();
        var table = IdTable(body, header, sorted);
        body.Append("    ").AppendLine(header);
        body.AppendLine("    {");
        body.Append("        switch (Find(").Append(table).AppendLine(", id))");
        body.AppendLine("        {");
        for (var i = 0; i < sorted.Count; ++i)
        {
            body.Append("            case ").Append(i.ToString(CultureInfo.InvariantCulture)).Append(": ").AppendLine(statement(sorted[i]));
        }

        body.AppendLine("        }");
        body.AppendLine();
        body.AppendLine("        throw Unknown(id);");
        body.AppendLine("    }");
        body.AppendLine();
    }

    // FNV-1a over the UTF-16 code units.
    private static uint Fnv(string text)
    {
        var hash = 2166136261u;
        foreach (var c in text)
        {
            hash = unchecked((hash ^ c) * 16777619u);
        }

        return hash;
    }

    private static string Literal(string text)
    {
        var builder = new StringBuilder(text.Length + 16);
        builder.Append('"');
        foreach (var c in text)
        {
            switch (c)
            {
                case '\n': builder.Append("\\n"); break;
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                default: builder.Append(c); break;
            }
        }

        return builder.Append('"').ToString();
    }

    // An entry of one kind: its spec, and the host's code for it (Arm: the switch arm's value, or a statement; Second: the
    // object's making, or an array's element setting).
    private sealed class Entry(string spec, string arm, string? second)
    {
        public string Spec { get; } = spec;

        public string Arm { get; } = arm;

        public string? Second { get; } = second;

        public int Id { get; set; }
    }

    private enum Scope
    {
        Few,
        Avalonia,
        ShareX,
    }

    private sealed class Surface(Compilation compilation, System.Collections.Immutable.ImmutableArray<string> views)
    {
        // What ShareX uses: the Avalonia types its code and views name (and whether it constructs them), and the member names.
        private readonly Dictionary<INamedTypeSymbol, bool> used = new(SymbolEqualityComparer.Default);
        private readonly HashSet<string> names = new(StringComparer.Ordinal);

        // The types the surface has (the used ones, their bases and template parts), and whether a theme can make them.
        private readonly Dictionary<INamedTypeSymbol, bool> closure = new(SymbolEqualityComparer.Default);

        // The view models themes bind to.
        private readonly HashSet<INamedTypeSymbol> data = new(SymbolEqualityComparer.Default);

        // The types declared whole (Theming/ThemeContract.cs).
        private readonly HashSet<INamedTypeSymbol> full = new(SymbolEqualityComparer.Default);

        // Value types and enums the included Avalonia properties hold.
        private readonly Dictionary<INamedTypeSymbol, bool> valueTypes = new(SymbolEqualityComparer.Default);

        // The Avalonia public types by simple name (a view's element names them).
        private readonly Dictionary<string, List<INamedTypeSymbol>> bySimple = new(StringComparer.Ordinal);

        private readonly Dictionary<string, Dictionary<string, Entry>> entries = Kinds.ToDictionary(k => k, _ => new Dictionary<string, Entry>(StringComparer.Ordinal), StringComparer.Ordinal);
        private readonly HashSet<string> done = new(StringComparer.Ordinal);
        private readonly List<INamedTypeSymbol> generics = [];

        // The lambdas of the binding paths and commands, one nested class per type: a class's cached delegates are allocated
        // when the class is first used, so only the types a theme binds to cost anything.
        private readonly Dictionary<string, (string Class, StringBuilder Code, int Count)> holders = new(StringComparer.Ordinal);

        public Dictionary<string, List<Entry>> Entries => this.entries.ToDictionary(e => e.Key, e => e.Value.Values.ToList(), StringComparer.Ordinal);

        public void WriteHolders(StringBuilder body)
        {
            foreach (var holder in this.holders.Values.OrderBy(h => h.Class, StringComparer.Ordinal))
            {
                body.Append("    private static class ").AppendLine(holder.Class);
                body.AppendLine("    {");
                body.Append(holder.Code);
                body.AppendLine("    }");
                body.AppendLine();
            }
        }

        public void Collect()
        {
            // .NET's few: the types a view names, and TimeSpan (a transition's duration).
            foreach (var special in new[]
            {
                SpecialType.System_String, SpecialType.System_Boolean, SpecialType.System_Byte,
                SpecialType.System_Int32, SpecialType.System_UInt32, SpecialType.System_Int64, SpecialType.System_Single, SpecialType.System_Double,
            })
            {
                this.AddType(compilation.GetSpecialType(special), Scope.Few, false);
            }

            if (compilation.GetTypeByMetadataName("System.TimeSpan") is { } span)
            {
                this.AddType(span, Scope.Few, false);
            }

            foreach (var reference in compilation.SourceModule.ReferencedAssemblySymbols)
            {
                if (AvaloniaAssemblies.Contains(reference.Name))
                {
                    this.Index(reference.GlobalNamespace);
                }
            }

            this.UseCode();
            this.UseViews();
            this.UseContract();
            foreach (var pair in this.used.ToList())
            {
                this.Include(pair.Key, pair.Value);
            }

            // What ShareX's code and views use: nothing else of Avalonia.
            foreach (var pair in this.closure.ToList())
            {
                this.AddType(pair.Key, Scope.Avalonia, pair.Value);
            }


            // The value types and enums the Avalonia properties hold.
            foreach (var pair in this.valueTypes.ToList())
            {
                this.AddType(pair.Key, Scope.Few, false);
            }

            foreach (var generic in this.generics.ToList())
            {
                this.AddGeneric(generic);
            }
        }

        private void Index(INamespaceSymbol ns)
        {
            var name = ns.ToDisplayString();
            if (!name.EndsWith(".Internal", StringComparison.Ordinal) && !name.Contains(".Internal.") && !name.EndsWith(".Private", StringComparison.Ordinal))
            {
                foreach (var type in ns.GetTypeMembers())
                {
                    if (!type.IsGenericType && IsPublic(type) && !Skipped(type))
                    {
                        if (!this.bySimple.TryGetValue(type.Name, out var list))
                        {
                            this.bySimple[type.Name] = list = [];
                        }

                        list.Add(type);
                    }
                }
            }

            foreach (var child in ns.GetNamespaceMembers())
            {
                this.Index(child);
            }
        }

        // An Avalonia type ShareX's code or views use (made: it constructs it).
        private void Use(ITypeSymbol? type, bool make)
        {
            if (type is not INamedTypeSymbol named)
            {
                return;
            }

            if (named.IsGenericType)
            {
                // A closed generic of ShareX's code (AvaloniaList<double>): as it is.
                if (!named.IsUnboundGenericType && Nameable(named) && named.ContainingAssembly is { } generic && (AvaloniaAssemblies.Contains(generic.Name) || generic.Name == "System.Private.CoreLib"
                    || generic.Name == "System.Collections") && named.TypeArguments.All(a => a is INamedTypeSymbol { IsGenericType: false }))
                {
                    this.NoteGeneric(named);
                }

                return;
            }

            if (named.ContainingAssembly is { } assembly && (AvaloniaAssemblies.Contains(assembly.Name) || (!this.inCode && SymbolEqualityComparer.Default.Equals(assembly, compilation.Assembly))) && IsPublic(named))
            {
                this.used[named] = make || (this.used.TryGetValue(named, out var before) && before);
            }
        }

        // The view models ShareX's views make data templates of (a DataTemplate's, a control theme's DataType): those a theme's
        // templates bind to; the others are its own views' (their paths are ShareX's compiled bindings).
        private void UseData(string ns, string name)
        {
            if (ClrNamespace(ns) is { } clr && compilation.GetTypeByMetadataName(clr + "." + name) is { } type)
            {
                this.data.Add(type);
            }
        }

        // The types ShareX's C# names, constructs and the members it uses.
        private void UseCode()
        {
            this.inCode = true;
            try
            {
                this.UseCodeCore();
            }
            finally
            {
                this.inCode = false;
            }
        }

        // Whether the code is being read (ShareX.Avalonia's own types are only admitted by its views' XAML and the contract).
        private bool inCode;

        private void UseCodeCore()
        {
            foreach (var tree in compilation.SyntaxTrees)
            {
                var model = compilation.GetSemanticModel(tree);
                foreach (var node in tree.GetRoot().DescendantNodes())
                {
                    switch (node)
                    {
                        case Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax or Microsoft.CodeAnalysis.CSharp.Syntax.ImplicitObjectCreationExpressionSyntax:
                            if (model.GetSymbolInfo(node).Symbol is IMethodSymbol { MethodKind: MethodKind.Constructor } constructor)
                            {
                                this.Use(constructor.ContainingType, true);
                            }

                            break;
                        case Microsoft.CodeAnalysis.CSharp.Syntax.SimpleNameSyntax name:
                            var symbol = model.GetSymbolInfo(name).Symbol;
                            if (symbol is INamedTypeSymbol type)
                            {
                                this.Use(type, false);
                            }
                            else if (symbol is IFieldSymbol or IPropertySymbol or IMethodSymbol or IEventSymbol)
                            {
                                this.names.Add(symbol.Name);
                                this.Use(symbol.ContainingType, false);
                            }

                            break;
                    }
                }
            }
        }

        // The types ShareX declares on purpose (Theming/ThemeContract.cs): made, with all their members.
        private void UseContract()
        {
            foreach (var attribute in compilation.Assembly.GetAttributes())
            {
                if (attribute.AttributeClass?.Name != "ThemeContractAttribute" || attribute.ConstructorArguments.Length != 1)
                {
                    continue;
                }

                foreach (var value in attribute.ConstructorArguments[0].Values)
                {
                    if (value.Value is INamedTypeSymbol type)
                    {
                        this.data.Add(type);
                        this.Use(type, true);
                        if (type.ContainingAssembly?.Name is "System.Private.CoreLib" or "System.Runtime" && IsPublic(type))
                        {
                            // A class of the runtime a theme's resources make (the number format of its color view), declared on purpose.
                            this.used[type] = true;
                        }

                        if (type is { Name: "TransformOperations", ContainingNamespace: { Name: "Transformation" } })
                        {
                            // No constructor of its own: the theme writes the operations back as the text Parse reads.
                            this.Put("text", Meta(type) + "(System.String)", $"{Name(type)}.Parse(text),");
                        }

                        if (!type.IsGenericType)
                        {
                            this.full.Add(type);
                        }
                    }
                }
            }
        }

        // Does the surface have this CLR member of the type: a name ShareX's code or views use, or a type declared whole.
        private bool Wants(INamedTypeSymbol type, string member) => this.names.Contains(member) || this.full.Contains(type);

        // The types ShareX's compiled views name (an element is made; a TargetType or x:DataType, {x:Type}, {x:Static} names) and
        // the members (attributes, property elements).
        private void UseViews()
        {
            foreach (var text in views)
            {
                System.Xml.Linq.XDocument document;
                try
                {
                    document = System.Xml.Linq.XDocument.Parse(text);
                }
                catch (System.Xml.XmlException)
                {
                    continue;
                }

                foreach (var element in document.Descendants())
                {
                    var local = element.Name.LocalName;
                    var dot = local.IndexOf('.');
                    if (dot > 0)
                    {
                        this.UseName(element.Name.NamespaceName, local.Substring(0, dot), false);
                        this.names.Add(local.Substring(dot + 1));
                    }
                    else
                    {
                        this.UseName(element.Name.NamespaceName, local, true);
                    }

                    foreach (var attribute in element.Attributes())
                    {
                        if (attribute.IsNamespaceDeclaration)
                        {
                            continue;
                        }

                        var attributeName = attribute.Name.LocalName;
                        var attributeDot = attributeName.IndexOf('.');
                        if (attributeDot > 0)
                        {
                            this.UseName(attribute.Name.NamespaceName.Length == 0 ? element.Name.NamespaceName : attribute.Name.NamespaceName, attributeName.Substring(0, attributeDot), false);
                            this.names.Add(attributeName.Substring(attributeDot + 1));
                        }
                        else if (attribute.Name.NamespaceName.Length == 0)
                        {
                            this.names.Add(attributeName);
                        }

                        var value = attribute.Value;

                        // A binding in ShareX's compiled views ({Binding}, {CompiledBinding}: compiled bindings by default)
                        // makes a CompiledBinding.
                        if (value.StartsWith("{Binding", StringComparison.Ordinal) || value.StartsWith("{CompiledBinding", StringComparison.Ordinal))
                        {
                            this.UseName("https://github.com/avaloniaui", "CompiledBinding", true);
                        }

                        if (attributeName is "TargetType" or "DataType")
                        {
                            this.UseQualified(element, value, false);
                            if (attributeName == "DataType" && local is "DataTemplate" or "TreeDataTemplate" or "ControlTheme" or "Style")
                            {
                                var colon = value.IndexOf(':');
                                var prefix = colon > 0 ? element.GetNamespaceOfPrefix(value.Substring(0, colon))?.NamespaceName : null;
                                if (prefix is not null)
                                {
                                    this.UseData(prefix, value.Substring(colon + 1));
                                }
                            }
                        }

                        for (var at = value.IndexOf("{x:", StringComparison.Ordinal); at >= 0; at = value.IndexOf("{x:", at + 3, StringComparison.Ordinal))
                        {
                            var close = value.IndexOf('}', at);
                            var inner = close > at ? value.Substring(at + 3, close - at - 3) : string.Empty;
                            if (inner.StartsWith("Type ", StringComparison.Ordinal))
                            {
                                this.UseQualified(element, inner.Substring(5).Trim(), false);
                            }
                            else if (inner.StartsWith("Static ", StringComparison.Ordinal))
                            {
                                var path = inner.Substring(7).Trim();
                                var member = path.LastIndexOf('.');
                                if (member > 0)
                                {
                                    this.UseQualified(element, path.Substring(0, member), false);
                                    this.names.Add(path.Substring(member + 1));
                                }
                            }
                        }
                    }
                }
            }
        }

        // A type named in a value, with an optional xmlns prefix (vm:Foo, Button).
        private void UseQualified(System.Xml.Linq.XElement element, string value, bool make)
        {
            var colon = value.IndexOf(':');
            var ns = colon > 0 ? element.GetNamespaceOfPrefix(value.Substring(0, colon))?.NamespaceName ?? string.Empty : element.GetDefaultNamespace().NamespaceName;
            this.UseName(ns, colon > 0 ? value.Substring(colon + 1) : value, make);
        }

        private void UseName(string ns, string name, bool make)
        {
            if (ns == "https://github.com/avaloniaui")
            {
                if (this.bySimple.TryGetValue(name, out var candidates))
                {
                    foreach (var candidate in candidates)
                    {
                        this.Use(candidate, make);
                    }
                }
            }
            else if (ClrNamespace(ns) is { } clr && compilation.GetTypeByMetadataName(clr + "." + name) is { } type)
            {
                this.Use(type, make);
            }
        }

        // A type of the surface, with its bases and the types its controls declare as template parts (a theme makes those).
        private void Include(INamedTypeSymbol type, bool make)
        {
            if (this.closure.TryGetValue(type, out var before))
            {
                if (make && !before)
                {
                    this.closure[type] = true;
                }

                return;
            }

            this.closure[type] = make;
            if (type.BaseType is { } baseType && baseType.ContainingAssembly is { } assembly && AvaloniaAssemblies.Contains(assembly.Name) && IsPublic(baseType))
            {
                this.Include(baseType, false);
            }

            foreach (var attribute in type.GetAttributes())
            {
                if (attribute.AttributeClass?.Name == "TemplatePartAttribute" && attribute.ConstructorArguments.Length == 2
                    && attribute.ConstructorArguments[1].Value is INamedTypeSymbol { IsGenericType: false } part && part.ContainingAssembly is { } partAssembly
                    && AvaloniaAssemblies.Contains(partAssembly.Name) && IsPublic(part))
                {
                    this.Include(part, true);
                }
            }
        }

        // A value type or enum an included Avalonia property holds (what a setter's value is made as), and the elements of a
        // list or array of them.
        private void NoteValue(ITypeSymbol type)
        {
            if (type is INamedTypeSymbol { IsGenericType: true } generic)
            {
                if (generic.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
                {
                    this.NoteValue(generic.TypeArguments[0]);
                }
                else if (generic.TypeArguments.Length == 1 && generic.Name is "IReadOnlyList" or "IList" or "IEnumerable" or "List" or "IReadOnlyCollection")
                {
                    this.NoteValue(generic.TypeArguments[0]);
                }

                return;
            }

            if (type is IArrayTypeSymbol array)
            {
                this.NoteValue(array.ElementType);
                return;
            }

            // A class an Avalonia property holds that is made from its name (a FontFamily from "Segoe UI, Arial"): the theme names
            // it, Avalonia's own constructor makes it. Only a constructor of one string and nothing else of the class, and only
            // FontFamily (the other classes' string constructors open files: a window icon, a bitmap).
            if (type is INamedTypeSymbol { TypeKind: TypeKind.Class, IsAbstract: false } text && text.ContainingAssembly is { } textAssembly
                && AvaloniaAssemblies.Contains(textAssembly.Name) && IsPublic(text) && !Skipped(text)
                && text.InstanceConstructors.FirstOrDefault(c => c.DeclaredAccessibility == Accessibility.Public && !Skipped(c) && c.Parameters.Length == 1
                    && c.Parameters[0].Type.SpecialType == SpecialType.System_String && c.Parameters[0].RefKind == RefKind.None) is not null
                && text.Name == "FontFamily")
            {
                this.Put("text", Meta(text) + "(System.String)", $"new {Name(text)}(text),");
                return;
            }

            if (type is INamedTypeSymbol { TypeKind: TypeKind.Enum or TypeKind.Struct } named && named.ContainingAssembly is { } assembly
                && (AvaloniaAssemblies.Contains(assembly.Name) || assembly.Name == "System.Private.CoreLib" && named.Name == "TimeSpan") && IsPublic(named))
            {
                this.valueTypes[named] = false;
            }
        }

        private static bool Skipped(ISymbol symbol)
        {
            foreach (var attribute in symbol.GetAttributes())
            {
                switch (attribute.AttributeClass?.Name)
                {
                    case "ObsoleteAttribute":
                    case "ExperimentalAttribute":
                    case "UnstableAttribute":
                    case "PrivateApiAttribute":
                    // Reflection or dynamic code (a reflection binding, a type converter): not for a Native AOT image.
                    case "RequiresUnreferencedCodeAttribute":
                    case "RequiresDynamicCodeAttribute":
                    case "RequiresAssemblyFilesAttribute":
                        return true;
                    case "EditorBrowsableAttribute" when attribute.ConstructorArguments.Length == 1 && attribute.ConstructorArguments[0].Value is 1:
                        return true;
                }
            }

            return false;
        }

        // The CLR namespace an XML namespace names (using:Namespace, clr-namespace:Namespace;assembly=Name), or null.
        private static string? ClrNamespace(string ns)
        {
            if (ns.StartsWith("using:", StringComparison.Ordinal))
            {
                return ns.Substring(6);
            }

            if (ns.StartsWith("clr-namespace:", StringComparison.Ordinal))
            {
                var semicolon = ns.IndexOf(';');
                return semicolon < 0 ? ns.Substring(14) : ns.Substring(14, semicolon - 14);
            }

            return null;
        }

        private static bool IsPublic(INamedTypeSymbol type)
        {
            for (var current = type; current is not null; current = current.ContainingType)
            {
                if (current.DeclaredAccessibility != Accessibility.Public)
                {
                    return false;
                }
            }

            return true;
        }

        // A type a generated expression can name: public, closed, not a pointer or a ref struct.
        private static bool Nameable(ITypeSymbol type)
        {
            switch (type)
            {
                case IArrayTypeSymbol array:
                    return Nameable(array.ElementType);
                case INamedTypeSymbol named:
                    return !named.IsRefLikeType && named.TypeKind is not (TypeKind.Error or TypeKind.Dynamic) && IsPublic(named) && !named.IsUnboundGenericType
                        && named.TypeArguments.All(Nameable);
                default:
                    return false;
            }
        }

        private static string Name(ITypeSymbol type) => type.ToDisplayString(Full);

        // A type's metadata name as the theme compiler writes it (System.Double; Avalonia.Collections.AvaloniaList<System.Double>).
        private static string Meta(ITypeSymbol type)
        {
            if (type is IArrayTypeSymbol array)
            {
                return Meta(array.ElementType) + "[]";
            }

            if (type is INamedTypeSymbol { IsGenericType: true } generic)
            {
                var definition = Qualified(generic.ConstructedFrom);
                return definition.Substring(0, definition.IndexOf('`')) + "<" + string.Join(",", generic.TypeArguments.Select(Meta)) + ">";
            }

            return Qualified(type);

            static string Qualified(ITypeSymbol symbol)
            {
                var name = symbol.MetadataName;
                for (var outer = symbol.ContainingType; outer is not null; outer = outer.ContainingType)
                {
                    name = outer.MetadataName + "+" + name;
                }

                return symbol.ContainingNamespace is { IsGlobalNamespace: false } ns ? ns.ToDisplayString() + "." + name : name;
            }
        }

        private void Put(string kind, string spec, string arm, string? second = null)
        {
            if (!this.entries[kind].ContainsKey(spec))
            {
                this.entries[kind][spec] = new Entry(spec, arm, second);
            }
        }

        // An entry whose code is a lambda: in the nested class of its type.
        private void PutHeld(string kind, string meta, string spec, string returnType, string expression)
        {
            if (this.entries[kind].ContainsKey(spec))
            {
                return;
            }

            if (!this.holders.TryGetValue(meta, out var holder))
            {
                holder = ("H" + this.holders.Count.ToString(CultureInfo.InvariantCulture), new StringBuilder(), 0);
            }

            var method = "M" + holder.Count.ToString(CultureInfo.InvariantCulture);
            holder.Code.Append("        public static ").Append(returnType).Append(' ').Append(method).Append("() => ").Append(expression).AppendLine(";");
            this.holders[meta] = (holder.Class, holder.Code, holder.Count + 1);
            this.Put(kind, spec, $"{holder.Class}.{method}(),");
        }

        // A type of the surface: its type entry (and its making, when a theme may make it), and what its members add.
        private void AddType(INamedTypeSymbol type, Scope scope, bool make)
        {
            if (type.IsGenericType || !IsPublic(type) || Skipped(type) || type.IsRefLikeType || type.IsImplicitlyDeclared || type.TypeKind is TypeKind.Delegate or TypeKind.Error)
            {
                return;
            }

            var meta = Meta(type);
            var name = Name(type);

            // C# 14's extension blocks are types the compiler makes (their name is not one).
            if (name.IndexOf('(') >= 0 || meta.IndexOf('<') >= 0 || meta.IndexOf('$') >= 0)
            {
                return;
            }

            // A theme makes only what ShareX makes (or a control's template part): what ShareX does not, its code has not. Its own
            // kind (new T), so the theme compiler checks it at build time like any other entry.
            this.Put("type", meta, $"typeof({name}),");
            if (make && scope is Scope.Avalonia or Scope.ShareX && CanNew(type))
            {
                this.Put("new", meta, $"new {name}(),");
            }

            if (type.TypeKind == TypeKind.Enum)
            {
                this.Put("enum", meta, $"({name})value,");
            }

            if (type.TypeKind is TypeKind.Struct or TypeKind.Enum || type.SpecialType is SpecialType.System_String or SpecialType.System_Double)
            {
                this.Put("array", meta, $"new {name}[length],", $"(({name}[])array)[index] = ({name})value!; return;");
            }

            if (type.TypeKind == TypeKind.Struct || make && scope == Scope.Avalonia && type.TypeKind == TypeKind.Class)
            {
                this.Ctors(type, meta, name);
            }

            if (make && scope == Scope.Avalonia && type.TypeKind is TypeKind.Class)
            {
                this.Items(type, meta, name);
            }

            if (scope is Scope.Avalonia or Scope.ShareX && type.TypeKind is TypeKind.Class or TypeKind.Struct or TypeKind.Interface)
            {
                this.Members(type, meta, name, scope);
            }
        }

        private static bool CanNew(INamedTypeSymbol type) =>
            type is { TypeKind: TypeKind.Class, IsAbstract: false, IsStatic: false }
            && type.InstanceConstructors.Any(c => c.Parameters.Length == 0 && c.DeclaredAccessibility == Accessibility.Public && !Skipped(c))
            && !type.GetMembers().Any(m => m is IFieldSymbol { IsRequired: true } or IPropertySymbol { IsRequired: true });

        private void AddGeneric(INamedTypeSymbol type)
        {
            if (!Nameable(type) || type.TypeKind is not (TypeKind.Class or TypeKind.Struct))
            {
                return;
            }

            var meta = Meta(type);
            var name = Name(type);
            this.Put("type", meta, $"typeof({name}),");
            if (CanNew(type))
            {
                this.Put("new", meta, $"new {name}(),");
            }

            this.Items(type, meta, name);
        }

        // (A closed generic ShareX's own code names: made as it is.)

        private void NoteGeneric(ITypeSymbol type)
        {
            switch (type)
            {
                case IArrayTypeSymbol array:
                    this.NoteGeneric(array.ElementType);
                    break;
                case INamedTypeSymbol { IsGenericType: true, IsUnboundGenericType: false } generic when Nameable(generic) && generic.TypeKind is TypeKind.Class or TypeKind.Struct:
                    if (this.done.Add(Meta(generic)))
                    {
                        this.generics.Add(generic);
                    }

                    break;
            }
        }

        // The constructors from numbers (structs and immutable objects the theme writes as values).
        private void Ctors(INamedTypeSymbol type, string meta, string name)
        {
            if (type.IsAbstract)
            {
                return;
            }

            foreach (var constructor in type.InstanceConstructors)
            {
                if (constructor.DeclaredAccessibility != Accessibility.Public || constructor.Parameters.Length is 0 or > 6 || Skipped(constructor))
                {
                    continue;
                }

                if (!constructor.Parameters.All(p => p.RefKind == RefKind.None && (p.Type.SpecialType is SpecialType.System_Double or SpecialType.System_Boolean or SpecialType.System_Single
                    or SpecialType.System_Int32 or SpecialType.System_UInt32 or SpecialType.System_Int64 or SpecialType.System_Byte || p.Type.TypeKind == TypeKind.Enum && Nameable(p.Type))))
                {
                    continue;
                }

                var spec = meta + "(" + string.Join(",", constructor.Parameters.Select(p => Meta(p.Type))) + ")";
                var arguments = string.Join(", ", constructor.Parameters.Select((p, i) => FromDouble(p.Type, "a" + i.ToString(CultureInfo.InvariantCulture))));
                this.Put("ctor", spec, $"new {name}({arguments}),");
            }
        }

        private static string FromDouble(ITypeSymbol type, string argument) => type.SpecialType switch
        {
            SpecialType.System_Double => argument,
            SpecialType.System_Boolean => argument + " != 0",
            SpecialType.System_Single => "(float)" + argument,
            SpecialType.System_Int32 => "(int)" + argument,
            SpecialType.System_UInt32 => "(uint)" + argument,
            SpecialType.System_Int64 => "(long)" + argument,
            SpecialType.System_Byte => "(byte)" + argument,
            _ => $"({Name(type)})(int){argument}",
        };

        // A class or struct that has an Add of one parameter (itself added to: a transitions list, an AvaloniaList).
        private void Items(INamedTypeSymbol type, string meta, string name)
        {
            if (type.IsAbstract || type.IsStatic || AddOf(type) is not { } element)
            {
                return;
            }

            this.Put("items", meta, $"(({name})target).Add(({element.ToDisplayString(Cast)})item!); return;");
        }

        private static ITypeSymbol? AddOf(ITypeSymbol type)
        {
            if (type.TypeKind == TypeKind.Interface)
            {
                foreach (var candidate in new[] { type }.Concat(type.AllInterfaces))
                {
                    if (candidate.GetMembers("Add").OfType<IMethodSymbol>().FirstOrDefault(m => !m.IsStatic && m.Parameters.Length == 1 && m.MethodKind == MethodKind.Ordinary) is { } found
                        && Nameable(found.Parameters[0].Type))
                    {
                        return found.Parameters[0].Type;
                    }
                }

                return null;
            }

            for (var current = type; current is not null; current = current.BaseType)
            {
                if (current.GetMembers("Add").OfType<IMethodSymbol>().FirstOrDefault(m => m is { IsStatic: false, DeclaredAccessibility: Accessibility.Public, MethodKind: MethodKind.Ordinary, IsGenericMethod: false }
                    && m.Parameters.Length == 1 && m.Parameters[0].RefKind == RefKind.None) is { } add)
                {
                    return Nameable(add.Parameters[0].Type) ? add.Parameters[0].Type : null;
                }
            }

            return null;
        }

        // Is the property the CLR wrapper of an Avalonia property (a static field of that name and Property, on the type or a base)?
        private static bool IsWrapper(INamedTypeSymbol type, string name)
        {
            for (var current = type; current is not null; current = current.BaseType)
            {
                foreach (var member in current.GetMembers(name + "Property"))
                {
                    if (member is IFieldSymbol { IsStatic: true } field && IsAvaloniaProperty(field.Type))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool IsAvaloniaProperty(ITypeSymbol type)
        {
            for (var current = type; current is not null; current = current.BaseType)
            {
                if (current.Name == "AvaloniaProperty" && current.ContainingNamespace.ToDisplayString() == "Avalonia")
                {
                    return true;
                }
            }

            return false;
        }

        private void Members(INamedTypeSymbol type, string meta, string name, Scope scope)
        {
            var isClass = type.TypeKind != TypeKind.Interface;
            var seen = new HashSet<string>(StringComparer.Ordinal);

            foreach (var member in type.GetMembers())
            {
                if (member.DeclaredAccessibility != Accessibility.Public || Skipped(member))
                {
                    continue;
                }

                switch (member)
                {
                    case IFieldSymbol { IsStatic: true } field when isClass:
                        this.Field(type, meta, name, field, scope);
                        break;
                    case IPropertySymbol property:
                        this.Property(type, meta, name, property, scope, seen);
                        break;
                    case IMethodSymbol { MethodKind: MethodKind.Ordinary, ReturnsVoid: true, IsStatic: false, IsGenericMethod: false } method when isClass && method.Parameters.Length <= 1:
                        this.Command(type, meta, name, method, scope);
                        break;
                }
            }

            // What the MVVM toolkit's generators add to ShareX's own types (not in this compilation): observable properties and
            // relay commands.
            if (scope == Scope.ShareX && type.TypeKind == TypeKind.Class && IsViewModel(type))
            {
                foreach (var member in type.GetMembers())
                {
                    if (member is IFieldSymbol field && field.GetAttributes().Any(a => a.AttributeClass?.Name == "ObservablePropertyAttribute"))
                    {
                        var property = Pascal(field.Name);
                        if (seen.Add(property) && Nameable(field.Type))
                        {
                            this.PathEntry(meta, name, property, Name(field.Type));
                        }
                    }
                    else if (member is IMethodSymbol method && method.GetAttributes().Any(a => a.AttributeClass?.Name == "RelayCommandAttribute"))
                    {
                        var property = (method.Name.EndsWith("Async", StringComparison.Ordinal) ? method.Name.Substring(0, method.Name.Length - 5) : method.Name) + "Command";
                        if (seen.Add(property))
                        {
                            this.PathEntry(meta, name, property, null);
                        }
                    }
                }
            }
        }

        private static string Pascal(string field)
        {
            var text = field.StartsWith("m_", StringComparison.Ordinal) ? field.Substring(2) : field.TrimStart('_');
            return text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text.Substring(1);
        }

        private void Field(INamedTypeSymbol type, string meta, string name, IFieldSymbol field, Scope scope)
        {
            if (field.IsConst || field.RefKind != RefKind.None)
            {
                return;
            }

            if (IsAvaloniaProperty(field.Type))
            {
                this.Put("property", meta + "." + field.Name, $"(global::Avalonia.AvaloniaProperty){name}.{field.Name},");
                if (field.Type is INamedTypeSymbol { IsGenericType: true } generic)
                {
                    this.NoteValue(generic.TypeArguments[generic.TypeArguments.Length - 1]);
                }

                return;
            }

            // Statics of Avalonia's (converters, gestures, brushes, named values) a name of ShareX's code or views is: ShareX's own
            // are not the theme's.
            if (scope == Scope.Avalonia && this.Wants(type, field.Name) && Nameable(field.Type))
            {
                this.Put("static", meta + "." + field.Name, $"{name}.{field.Name},");
            }
        }

        private void Property(INamedTypeSymbol type, string meta, string name, IPropertySymbol property, Scope scope, HashSet<string> seen)
        {
            // ShareX's views are only styled; its view models are what a theme's templates bind to.
            if (property.IsIndexer || property.RefKind != RefKind.None || !Nameable(property.Type) || scope == Scope.ShareX && !IsViewModel(type))
            {
                return;
            }

            if (property.IsStatic)
            {
                if (scope == Scope.Avalonia && this.Wants(type, property.Name) && property.GetMethod is { DeclaredAccessibility: Accessibility.Public } && property.SetMethod is null)
                {
                    this.Put("static", meta + "." + property.Name, $"{name}.{property.Name},");
                }

                return;
            }

            // CLR members of Avalonia's: only when a name ShareX's code or views use is theirs.
            if (type.TypeKind == TypeKind.Interface || type.IsStatic || IsWrapper(type, property.Name) || scope == Scope.Avalonia && !this.Wants(type, property.Name))
            {
                return;
            }

            seen.Add(property.Name);
            var settable = property.SetMethod is { DeclaredAccessibility: Accessibility.Public, IsInitOnly: false } && type.TypeKind == TypeKind.Class;
            if (settable)
            {
                if (scope == Scope.Avalonia)
                {
                    this.NoteValue(property.Type);
                }

                this.Put("member", meta + "." + property.Name, $"(({name})target).{property.Name} = ({Name(property.Type)})value!; return;");
            }

            if (property.GetMethod is { DeclaredAccessibility: Accessibility.Public } && type.TypeKind == TypeKind.Class && AddOf(property.Type) is { } element
                && property.Type.SpecialType != SpecialType.System_String && property.Type is not IArrayTypeSymbol)
            {
                this.Put("collection", meta + "." + property.Name, $"(({name})target).{property.Name}.Add(({element.ToDisplayString(Cast)})item!); return;");
            }

            if (property.GetMethod is { DeclaredAccessibility: Accessibility.Public })
            {
                this.PathEntry(meta, name, property.Name, settable ? Name(property.Type) : null);
            }
        }

        // A binding path's CLR property: read by a lambda, written when it has a public setter (writeType: its type).
        private void PathEntry(string meta, string name, string property, string? writeType)
        {
            // Not generic (no instantiation per value type): the value is boxed, its type is the setter's, or object.
            var setter = writeType is not null ? $"static (o, v) => (({name})o).{property} = ({writeType})v!" : "null";
            this.PutHeld("path", meta, meta + "." + property, "global::Avalonia.Data.Core.IPropertyInfo",
                $"new global::Avalonia.Data.Core.ClrPropertyInfo(\"{property}\", static o => (({name})o).{property}, {setter}, typeof({writeType ?? "object"}))");
        }

        private bool IsViewModel(INamedTypeSymbol type) => type.ContainingNamespace.ToDisplayString() == "ShareX.AvaloniaUI.ViewModels" && this.data.Contains(type);

        private void Command(INamedTypeSymbol type, string meta, string name, IMethodSymbol method, Scope scope)
        {
            if (scope == Scope.Avalonia && !this.Wants(type, method.Name) || scope == Scope.ShareX && !IsViewModel(type))
            {
                return;
            }

            string argument;
            if (method.Parameters.Length == 0)
            {
                argument = string.Empty;
            }
            else if (method.Parameters[0] is { RefKind: RefKind.None } parameter && Nameable(parameter.Type))
            {
                argument = $"({parameter.Type.ToDisplayString(Cast)})p!";
            }
            else
            {
                return;
            }

            this.PutHeld("command", meta, meta + "." + method.Name, "global::System.Action<object, object?>", $"static (o, p) => (({name})o).{method.Name}({argument})");
        }
    }
}
