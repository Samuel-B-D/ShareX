namespace ShareX.ThemeCompiler;

using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Diagnostics;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Markup.Xaml.Templates;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.Transformation;
using Avalonia.Styling;

/// <summary>
/// Walks the objects a theme's compiled XAML made and writes the C# that makes them again through ShareX's host table
/// (ShareX.ThemeCore/ThemeHost.cs): one exported ShareXCreateTheme building the root dictionary, its entries deferred (each
/// a function, called when the entry is first looked up, as Avalonia's compiled XAML does), one function per template
/// (instantiated here against nothing, and walked), and the geometries' and icons' data as static data.
/// </summary>
internal sealed partial class Emitter
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static readonly ThemeVariant[] Variants = [ThemeVariant.Light, ThemeVariant.Dark, ThemeVariant.Default];

    private readonly Surface surface;
    private readonly StringBuilder functions = new(1 << 20);
    private readonly StringBuilder data = new(1 << 16);

    // The theme's resources, by value (what a StaticResource made: the entry is looked up again, not made twice).
    private readonly Dictionary<object, object> resourceOf = new(ReferenceEqualityComparer.Instance);

    // The icons: the theme's compiled Icons (ShareX.Icons.Icons, its SVG files), the resource Icon.<Name> each, by image.
    private readonly Dictionary<object, string> iconOf = new(ReferenceEqualityComparer.Instance);

    // The accent-made values (bindings the theme's own arithmetic follows the app's accent for): each distinct one a cell the
    // theme DLL keeps by number, its formula as data (kind, cell, steps) the DLL's ShareXThemeAccent export computes from.
    private readonly Dictionary<string, int> accentCells = new(StringComparer.Ordinal);
    private readonly List<byte[]> accentEntries = [];

    // Public statics of Avalonia and ShareX (converters, gestures, brushes...), by value.
    private readonly Dictionary<object, string> staticOf = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Type, List<(object Value, string Name)>> valueStatics = [];

    // Every Avalonia property, and the field each is known by.
    private readonly List<AvaloniaProperty> properties = [];
    private readonly Dictionary<AvaloniaProperty, string> propertyName = new(ReferenceEqualityComparer.Instance);

    private readonly Dictionary<Type, object> defaults = [];
    private readonly Dictionary<Type, List<PropertyInfo>> clrMembers = [];

    // Past this many locals a function hands its styles to functions of their own (Chunk).
    private const int MaxLocals = 100;

    private int functionCount;
    private int dataCount;
    private int templateCount;
    private int objectCount;

    // A type of the theme's own (the class of a dictionary or of styles its XAML loads: ShareXThemeResources, ControlStyles) is made
    // as its nearest base type of the surface: its members are what its XAML set.
    private Type SurfaceType(object value)
    {
        var type = value.GetType();
        while (type.Assembly == this.themeAssembly && type.BaseType is { } baseType)
        {
            type = baseType;
        }

        return type;
    }

    private readonly Assembly themeAssembly;

    public Emitter(Surface surface, Assembly theme)
    {
        this.themeAssembly = theme;
        this.surface = surface;
        this.ReadIcons(theme);
        this.ReadProperties();
        this.ReadStatics(theme);
    }

    public string Summary => $"{this.functionCount} functions, {this.templateCount} templates, {this.objectCount} objects, {this.dataCount} data blocks";

    /// <summary>The theme DLL's C#: ShareXCreateTheme and the functions it refers to.</summary>
    public string Theme(ResourceDictionary root)
    {
        var entries = new List<(object Key, object? Value)>();
        var themes = new Dictionary<ThemeVariant, List<(object Key, object? Value)>>();
        Collect(root, entries, themes);

        // Each icon is the resource Icon.<Name>, unless the theme gives its variants their own (an icon in each one's ink):
        // the root's would be found first.
        var perVariant = new HashSet<object>();
        foreach (var variant in themes.Values)
        {
            foreach (var (key, _) in variant)
            {
                perVariant.Add(key);
            }
        }

        foreach (var (image, key) in this.iconOf)
        {
            if (!perVariant.Contains(key))
            {
                entries.Add((key, image));
            }
        }

        foreach (var (key, value) in entries)
        {
            if (value is not null && !value.GetType().IsValueType && value is not string)
            {
                this.resourceOf.TryAdd(value, key);
            }
        }

        var body = new Body(this, null);
        body.Line($"return {this.Dictionary(body, entries, themes)};");

        var code = new StringBuilder(this.functions.Length + this.data.Length + 4096);
        code.AppendLine("// <auto-generated/> by ShareX.ThemeCompiler from the theme's compiled AXAML: what it makes, made again through");
        code.AppendLine("// ShareX's host table by the ids of ShareX's theme surface.");
        code.AppendLine("namespace ShareX.Themes.Native;");
        code.AppendLine();
        code.AppendLine("using System;");
        code.AppendLine("using System.Runtime.CompilerServices;");
        code.AppendLine("using System.Runtime.InteropServices;");
        code.AppendLine();
        code.AppendLine("public static unsafe class Theme");
        code.AppendLine("{");
        code.AppendLine("    [UnmanagedCallersOnly(EntryPoint = \"ShareXCreateTheme\", CallConvs = new[] { typeof(CallConvStdcall) })]");
        code.AppendLine("    public static nint CreateTheme(ThemeHost* h)");
        code.AppendLine("    {");
        code.Append(body.Code);
        code.AppendLine("    }");
        code.AppendLine();
        code.AppendLine("    // The theme surface this theme was compiled against (its hash): ShareX refuses a theme built for another.");
        code.AppendLine("    [UnmanagedCallersOnly(EntryPoint = \"ShareXThemeSurface\", CallConvs = new[] { typeof(CallConvStdcall) })]");
        code.AppendLine($"    public static uint Surface() => {this.surface.Hash}u;");
        code.AppendLine();
        if (this.accentEntries.Count > 0)
        {
            // The app's accent color and variant changed: the theme computes its accent-made values (AccentCells, its own
            // arithmetic) and sets them in the cells its bindings follow.
            var accents = this.Data(this.accentEntries.SelectMany(entry => entry).ToArray());
            code.AppendLine("    [UnmanagedCallersOnly(EntryPoint = \"ShareXThemeAccent\", CallConvs = new[] { typeof(CallConvStdcall) })]");
            code.AppendLine("    public static void Accent(ThemeHost* h, uint accent, int dark)");
            code.AppendLine("    {");
            code.AppendLine($"        AccentCells.Update(h, {accents}, accent, dark, {this.surface.Id("ctor", "Avalonia.Media.Color(System.Byte,System.Byte,System.Byte,System.Byte)")});");
            code.AppendLine("    }");
            code.AppendLine();
        }

        code.AppendLine("    private static nint S(ThemeHost* h, string text)");
        code.AppendLine("    {");
        code.AppendLine("        fixed (char* p = text)");
        code.AppendLine("        {");
        code.AppendLine("            return h->Str(p, text.Length);");
        code.AppendLine("        }");
        code.AppendLine("    }");
        code.Append(this.functions);
        code.Append(this.data);
        code.AppendLine("}");
        return code.ToString();
    }

    // A dictionary's entries, its merged dictionaries' first (an entry of its own overrides theirs, a later merged
    // dictionary an earlier one's: Avalonia's lookup order), each forced (a deferred entry made now).
    private static void Collect(ResourceDictionary dictionary, List<(object Key, object? Value)> entries, Dictionary<ThemeVariant, List<(object Key, object? Value)>> themes)
    {
        foreach (var merged in dictionary.MergedDictionaries)
        {
            Collect(merged as ResourceDictionary ?? throw new ThemeException($"a merged dictionary of type {merged.GetType()} is not supported"), entries, themes);
        }

        foreach (var (variant, provider) in dictionary.ThemeDictionaries)
        {
            if (!themes.TryGetValue(variant, out var list))
            {
                themes[variant] = list = [];
            }

            if (provider is not ResourceDictionary theme || theme.MergedDictionaries.Count > 0 || theme.ThemeDictionaries.Count > 0)
            {
                throw new ThemeException($"the theme dictionary {variant} must be a plain ResourceDictionary");
            }

            Add(theme, list);
        }

        Add(dictionary, entries);

        static void Add(ResourceDictionary dictionary, List<(object Key, object? Value)> into)
        {
            var inner = typeof(ResourceDictionary).GetField("_inner", Instance)!.GetValue(dictionary) as IDictionary;
            foreach (var key in dictionary.Keys.ToArray())
            {
                if (inner?[key]?.GetType().Name == "NotSharedDeferredItem")
                {
                    throw new ThemeException($"the resource {key} is not shared (x:Shared=False), which is not supported");
                }

                dictionary.TryGetValue(key, out var value);
                into.RemoveAll(entry => Equals(entry.Key, key));
                into.Add((key, value));
            }
        }
    }

    // A dictionary made: its entries, then its variants' dictionaries and their entries; its local.
    private string Dictionary(Body body, List<(object Key, object? Value)> entries, Dictionary<ThemeVariant, List<(object Key, object? Value)>> themes)
    {
        var made = body.Let($"h->Dictionary({entries.Count})");
        foreach (var (key, value) in entries)
        {
            this.Entry(body, made, key, value);
        }

        foreach (var (variant, list) in themes)
        {
            var theme = body.Let($"h->ThemeDictionary({made}, {VariantCode(variant)})");
            foreach (var (key, value) in list)
            {
                this.Entry(body, theme, key, value);
            }
        }

        return made;
    }

    // A dictionary the theme keys as one of its resources (a look option's, which ShareX merges over the theme while the
    // option is on): made as the root is, its entries deferred, its variants' own.
    private string Dictionary(Body body, ResourceDictionary dictionary)
    {
        var entries = new List<(object Key, object? Value)>();
        var themes = new Dictionary<ThemeVariant, List<(object Key, object? Value)>>();
        Collect(dictionary, entries, themes);
        return this.Dictionary(body, entries, themes);
    }

    // The variants the host knows by number: Avalonia's three, and ShareX's own (ThemeManager.ShareXLight and ShareXDark, which
    // inherit Light and Dark), by key.
    private static int VariantCode(ThemeVariant? variant) =>
        variant is null ? -1
            : Array.IndexOf(Variants, variant) is >= 0 and var index ? index
            : variant.Key.ToString() == "ShareXLight" ? 3
            : variant.Key.ToString() == "ShareXDark" ? 4
            : throw new ThemeException($"the theme variant {variant} is not supported (Light, Dark, Default, ShareXLight, ShareXDark)");

    // An entry: a value made at once (numbers, structs, strings), or a deferred one, made by its function when first
    // looked up (called with the dictionary that holds it).
    private void Entry(Body body, string dictionary, object key, object? value)
    {
        var keyCode = this.Key(body, key);
        if (value is null || value.GetType().IsValueType || value is string)
        {
            body.Line($"h->Entry({dictionary}, {keyCode}, {this.Value(body, value)});");
            return;
        }

        var function = this.Function("R", "nint owner", value, out _);
        body.Line($"h->Deferred({dictionary}, {keyCode}, &{function});");
    }

    private string Key(Body body, object key) => key switch
    {
        string text => Str(text),
        Type type => $"h->Type({this.TypeId(type)})",
        _ => throw new ThemeException($"a resource key of type {key.GetType()} is not supported"),
    };

    // A function making an object (a deferred entry's value, a template's root): its name.
    private string Function(string prefix, string parameter, object root, out Body body, Action<Body>? before = null)
    {
        var name = prefix + this.functionCount++;
        body = new Body(this, root) { HasOwner = parameter == "nint owner", IsTemplate = prefix == "T" };
        before?.Invoke(body);
        var made = this.Value(body, root);
        body.Line($"return {made};");
        this.functions.AppendLine();
        this.functions.AppendLine("    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]");
        this.functions.AppendLine($"    private static nint {name}(ThemeHost* h, {parameter})");
        this.functions.AppendLine("    {");
        this.functions.Append(body.Code);
        this.functions.AppendLine("    }");
        return name;
    }

    // A function (not an export: called by the function that needs the value) making one object of a long list: the call that gives it.
    private string Chunk(object root, bool hasOwner)
    {
        var name = "C" + this.functionCount++;
        var body = new Body(this, root) { HasOwner = hasOwner };
        var made = this.Value(body, root);
        body.Line($"return {made};");
        this.functions.AppendLine();
        this.functions.AppendLine($"    private static nint {name}(ThemeHost* h{(hasOwner ? ", nint owner" : string.Empty)})");
        this.functions.AppendLine("    {");
        this.functions.Append(body.Code);
        this.functions.AppendLine("    }");
        return $"{name}(h{(hasOwner ? ", owner" : string.Empty)})";
    }

    /// <summary>The code of a value: a handle (nint) expression, its making written into the body first.</summary>
    public string Value(Body body, object? value)
    {
        if (value is null)
        {
            return "0";
        }

        if (body.Made.TryGetValue(value, out var local))
        {
            return local;
        }

        if (!ReferenceEquals(value, body.Root))
        {
            if (this.resourceOf.TryGetValue(value, out var key))
            {
                return body.Remember(value, body.Let($"h->Resource({this.Key(body, key)})"));
            }

        }

        if (!value.GetType().IsValueType && value is not string && this.staticOf.TryGetValue(value, out var member))
        {
            return body.Remember(value, body.Let($"h->Static({this.surface.Id("static", member)})"));
        }

        switch (value)
        {
            case string text:
                return Str(text);
            case double number:
                return $"h->Number(0, {Double(number)})";
            case float number:
                return $"h->Number(1, {Double(number)})";
            case int number:
                return $"h->Number(2, {number})";
            case bool flag:
                return $"h->Number(3, {(flag ? 1 : 0)})";
            case long number:
                return $"h->Number(4, {number})";
            case uint number:
                return $"h->Number(5, {number})";
            case byte number:
                return $"h->Number(6, {number})";
            case Enum:
                return $"h->Enum({this.surface.Id("enum", Surface.TypeName(value.GetType()))}, {Convert.ToInt64(value, CultureInfo.InvariantCulture)})";
            case Type type:
                return $"h->Type({this.TypeId(type)})";
            case AvaloniaProperty property:
                return $"h->Property({this.PropertyId(property)})";
            case Selector selector:
                return this.Selector(body, selector);
            case StreamGeometry geometry when Recording.Of(geometry) is { } commands:
                return body.Remember(value, body.Let($"h->Geometry({this.Data(commands)})"));
            case ResourceDictionary dictionary:
                return body.Remember(value, this.Dictionary(body, dictionary));
            case DynamicResourceExtension dynamic:
                return body.Remember(value, this.DynamicResource(body, dynamic));
            case CompiledBindingPath path:
                return body.Remember(value, this.Path(body, path));
            case BindingBase binding when this.Accent(body, binding) is { } accent:
                return body.Remember(value, accent);
            case BoxShadows { Count: 0 }:
                return "h->BoxShadow(0.0, 0.0, 0.0, 0.0, 0, 2)";
            case BoxShadows { Count: 1 } shadows:
            {
                var shadow = shadows[0];
                return $"h->BoxShadow({Double(shadow.OffsetX)}, {Double(shadow.OffsetY)}, {Double(shadow.Blur)}, {Double(shadow.Spread)}, 0x{shadow.Color.ToUInt32():X8}, {(shadow.IsInset ? 1 : 0)})";
            }
        }

        // Transform operations ("scale(0.98)", "translateY(-8px) scale(0.98)"): written back as the text TransformOperations.Parse reads
        // (the surface's text entry for it), since they have no constructor of their own.
        if (value is TransformOperations operations)
        {
            return body.Remember(value, body.Let($"h->Text({this.surface.Id("text", "Avalonia.Media.Transformation.TransformOperations(System.String)")}, {Str(TransformText(operations))})"));
        }

        // A name-made object (a FontFamily): the text its constructor was given, made again by that constructor.
        if (value is FontFamily family)
        {
            return body.Remember(value, body.Let($"h->Text({this.surface.Id("text", "Avalonia.Media.FontFamily(System.String)")}, {Str(FamilyText(family))})"));
        }

        if (Ctor(value) is { } ctor)
        {
            var arguments = string.Join(", ", ctor.Arguments.Select(Double));
            var padding = string.Concat(Enumerable.Repeat(", 0", 6 - ctor.Arguments.Length));
            return $"h->Ctor({this.surface.Id("ctor", ctor.Spec)}, {arguments}{padding})";
        }

        if (this.valueStatics.TryGetValue(value.GetType(), out var named) && named.Find(n => n.Value.Equals(value)).Name is { } staticName)
        {
            return $"h->Static({this.surface.Id("static", staticName)})";
        }

        if (value is Array array)
        {
            var element = this.surface.Id("array", Surface.TypeName(value.GetType().GetElementType()!));
            var made = body.Remember(value, body.Let($"h->NewArray({element}, {array.Length})"));
            for (var i = 0; i < array.Length; ++i)
            {
                body.Line($"h->ArraySet({made}, {element}, {i}, {this.Value(body, array.GetValue(i))});");
            }

            return made;
        }

        if (value.GetType().IsValueType)
        {
            throw new ThemeException($"a value of type {value.GetType()} ({value}) is not supported: add it to the compiler's constructors");
        }

        if (TemplateKind(value) is { } kind)
        {
            return this.Template(body, value, kind);
        }

        return this.Object(body, value);
    }

    // An object made by its type's parameterless constructor, then its members set.
    private string Object(Body body, object value)
    {
        var type = this.SurfaceType(value);
        if (value is BindingBase and not (TemplateBinding or CompiledBinding or MultiBinding))
        {
            throw new ThemeException($"a binding of type {type} is not supported");
        }

        ++this.objectCount;
        var made = body.Remember(value, body.Let($"h->New({this.surface.Id("new", Surface.TypeName(type))})"));
        this.Members(body, value, made);
        if (value is CompiledBinding compiled
            && typeof(CompiledBinding).GetProperty("DefaultAnchor", Instance)!.GetValue(compiled) is WeakReference { Target: { } anchor }
            && body.Made.TryGetValue(anchor, out var anchorLocal))
        {
            body.Line($"h->BindingAnchor({made}, {anchorLocal});");
        }

        // A list's items (a Styles is an Avalonia object that is also the list of its styles).
        if (value is Styles styles)
        {
            var items = this.surface.Id("items", Surface.TypeName(type));
            foreach (var item in (IEnumerable<IStyle>)styles)
            {
                // Each style in a function of its own: all of the application styles in one would be thousands of locals, a stack
                // frame of tens of kilobytes that needs the runtime's stack probe (which a theme DLL has not, on ARM64) and is
                // slow to compile.
                body.Line($"h->AddItem({made}, {items}, {this.Chunk(item, body.HasOwner)});");
            }
        }
        else if (value is IList list && value is not AvaloniaObject)
        {
            var items = this.surface.Id("items", Surface.TypeName(type));
            foreach (var item in list)
            {
                body.Line($"h->AddItem({made}, {items}, {this.Value(body, item)});");
            }
        }

        if (value is ISupportInitialize)
        {
            body.Line($"h->EndInit({made});");
        }

        return made;
    }

    // What differs from a new instance of the type: its name (registered in the template's name scope), its CLR
    // properties and collections, its Avalonia properties set (locally or by the template), its bindings.
    private void Members(Body body, object value, string made)
    {
        var type = this.SurfaceType(value);
        var fresh = this.Default(type);
        if (value is StyledElement { Name: { } name })
        {
            body.Line($"h->Name({made}, {Str(name)});");
        }

        foreach (var member in this.ClrMembers(type))
        {
            var current = member.GetValue(value);
            var initial = member.GetValue(fresh);
            if (IsCollection(member.PropertyType, current) && initial is not null)
            {
                var items = Items(current!, member).ToList();
                var initialItems = Items(initial, member).ToList();
                if (items.SequenceEqual(initialItems))
                {
                    continue;
                }

                if (initialItems.Count > 0)
                {
                    throw new ThemeException($"{type.Name}.{member.Name}: a collection that has items of its own is not supported");
                }

                var id = this.surface.Id("collection", type, member.Name);
                foreach (var item in items)
                {
                    // A long function is a stack frame of kilobytes (the compiler keeps no slot free for a local past 1024, and needs the runtime's stack probe for it, which a theme DLL has not on ARM64): the styles of a big control theme are made by functions of their own.
                    var itemCode = item is IStyle && body.Locals > MaxLocals ? this.Chunk(item, body.HasOwner) : this.Value(body, item);
                    body.Line($"h->Add({made}, {id}, {itemCode});");
                }

                continue;
            }

            if (member.SetMethod is not { IsPublic: true } || Same(current, initial))
            {
                continue;
            }

            body.Line($"h->SetMember({made}, {this.surface.Id("member", type, member.Name)}, {this.Value(body, current)}); // {member.Name}");
        }

        if (value is not AvaloniaObject target)
        {
            return;
        }

        var bindings = Recorder.Of(target);
        var initialTarget = (AvaloniaObject)fresh;
        foreach (var property in AvaloniaPropertyRegistry.Instance.GetRegisteredDirect(type))
        {
            if (property.IsReadOnly || property.Name == "Name" || SideEffect(property) || bindings?.Exists(binding => binding.Property == property) == true)
            {
                continue;
            }

            // An empty collection: the control's own (a text block's inlines, made for its text).
            var direct = target.GetValue(property);
            if (direct is IList { Count: 0 })
            {
                continue;
            }

            if (!Same(direct, initialTarget.GetValue(property)))
            {
                body.Line($"h->Set({made}, {this.PropertyId(property)}, {this.Value(body, direct)}, {(int)BindingPriority.LocalValue}); // {property.OwnerType.Name}.{property.Name}");
            }
        }

        foreach (var property in this.properties)
        {
            // A property XAML cannot name (no public field: Avalonia's own state, set as a side effect) is not the theme's.
            // The name: its own op (Name), which registers it in the template's scope too.
            if (property.IsDirect || property == StyledElement.NameProperty || SideEffect(property) || !this.propertyName.ContainsKey(property) || bindings?.Exists(binding => binding.Property == property) == true)
            {
                continue;
            }

            if (!target.IsSet(property))
            {
                continue;
            }

            // Set locally, by the template, or as a current value (a grid's row heights parsed from "*,Auto": Unset,
            // overridden; the host sets those with SetCurrentValue).
            var diagnostic = target.GetDiagnostic(property);
            if (diagnostic.Priority is not (BindingPriority.LocalValue or BindingPriority.Template) && !(diagnostic.Priority == BindingPriority.Unset && diagnostic.IsOverriddenCurrentValue))
            {
                continue;
            }

            // An empty collection a new instance has none of: the control's own (a text block's inlines, made for its text).
            if (diagnostic.Value is IList { Count: 0 } && initialTarget.GetValue(property) is null)
            {
                continue;
            }

            // A collection the new instance has already (a brush's gradient stops): its items added to it.
            if (diagnostic.Value is IList list && initialTarget.GetValue(property) is IList initialList && list.GetType() == initialList.GetType())
            {
                if (initialList.Count > 0)
                {
                    throw new ThemeException($"{type.Name}.{property.Name}: a collection that has items of its own is not supported");
                }

                foreach (var item in list)
                {
                    body.Line($"h->AddTo({made}, {this.PropertyId(property)}, {this.Value(body, item)});");
                }

                continue;
            }

            if (initialTarget.IsSet(property))
            {
                var initialDiagnostic = initialTarget.GetDiagnostic(property);
                if (initialDiagnostic.Priority == diagnostic.Priority && Same(diagnostic.Value, initialDiagnostic.Value))
                {
                    continue;
                }
            }

            body.Line($"h->Set({made}, {this.PropertyId(property)}, {this.Value(body, diagnostic.Value)}, {(int)diagnostic.Priority}); // {property.OwnerType.Name}.{property.Name}");
        }

        foreach (var (property, binding) in bindings ?? [])
        {
            body.Line($"h->Bind({made}, {this.PropertyId(property)}, {this.Value(body, binding)}); // {property.OwnerType.Name}.{property.Name}");
        }
    }

    // Values Avalonia sets itself, not the XAML: a binding's validation errors, a list's selection model (made when read).
    private static bool SideEffect(AvaloniaProperty property) =>
        property.Name is "Errors" or "HasErrors" && property.OwnerType.Name == "DataValidationErrors"
        || property.Name is "Selection" or "SelectedItems" && typeof(SelectingItemsControl).IsAssignableFrom(property.OwnerType);

    private object Default(Type type)
    {
        if (!this.defaults.TryGetValue(type, out var fresh))
        {
            fresh = (type.GetConstructor(Type.EmptyTypes) is null ? null : Activator.CreateInstance(type))
                ?? throw new ThemeException($"an object of type {type} cannot be made (no parameterless constructor)");
            this.defaults[type] = fresh;
        }

        return fresh;
    }

    // The CLR properties a theme may set: public, readable, not an Avalonia property's wrapper, not the name.
    private List<PropertyInfo> ClrMembers(Type type)
    {
        if (this.clrMembers.TryGetValue(type, out var list))
        {
            return list;
        }

        list = [];
        foreach (var member in type.GetProperties(BindingFlags.Instance | BindingFlags.Public))
        {
            // Not the theme's: a list's capacity and reset behavior, an items control's view of its items and selection
            // model (made on first use), a control's name (its own op, which registers it).
            if (member.GetIndexParameters().Length > 0 || member.GetMethod is not { IsPublic: true } || member.IsDefined(typeof(ObsoleteAttribute))
                || member.Name is "Name" or "Capacity" or "ResetBehavior" or "ItemsView" or "Selection" or "SelectedItems")
            {
                continue;
            }

            if (typeof(AvaloniaObject).IsAssignableFrom(type) && AvaloniaPropertyRegistry.Instance.FindRegistered(type, member.Name) is not null)
            {
                continue;
            }

            // Templates' content is walked as the template's function; a binding's internals, not as members.
            if (TemplateKind(type) is not null && member.Name == "Content")
            {
                continue;
            }

            if (member.SetMethod is { IsPublic: true } || IsCollection(member.PropertyType, null))
            {
                list.Add(member);
            }
        }

        // As XAML sets them: what a style or setter is about first (its target type, selector, base, property), then the
        // other members, then the collections (its setters, children, items).
        list.Sort((a, b) => Rank(a).CompareTo(Rank(b)) is var byRank and not 0 ? byRank : string.CompareOrdinal(a.Name, b.Name));
        this.clrMembers[type] = list;
        return list;

        static int Rank(PropertyInfo member) =>
            member.Name is "TargetType" or "Selector" or "BasedOn" or "Property" or "DataType" ? 0
            : IsCollection(member.PropertyType, null) ? 2 : 1;
    }

    // A list, a collection, or anything enumerable with a public Add (a control's gesture recognizers).
    private static bool IsCollection(Type type, object? value) =>
        // A resource dictionary is a value (made whole, set on its style or control theme), not a collection of key-value pairs.
        type != typeof(string) && !typeof(Avalonia.Controls.IResourceDictionary).IsAssignableFrom(type) && value is not Avalonia.Controls.IResourceDictionary && (typeof(IList).IsAssignableFrom(type) || value is IList
            || type.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(ICollection<>))
            || typeof(IEnumerable).IsAssignableFrom(type) && type.GetMethods(BindingFlags.Instance | BindingFlags.Public).Any(m => m.Name == "Add" && m.GetParameters().Length == 1));

    private static IEnumerable<object?> Items(object collection, PropertyInfo member)
    {
        foreach (var item in (IEnumerable)collection)
        {
            // A control's pseudo-classes are its own state, not the theme's.
            if (member.Name == "Classes" && item is string name && name.StartsWith(':'))
            {
                continue;
            }

            yield return item;
        }
    }

    private static bool Same(object? a, object? b)
    {
        if (ReferenceEquals(a, b))
        {
            return true;
        }

        if (a is null || b is null)
        {
            return false;
        }

        // A date a control starts with is the moment it was made (a date picker's today): two instances differ by milliseconds.
        if (a is DateTimeOffset first && b is DateTimeOffset second)
        {
            return (first - second).Duration() < TimeSpan.FromMinutes(1);
        }

        if (a is DateTime firstTime && b is DateTime secondTime)
        {
            return (firstTime - secondTime).Duration() < TimeSpan.FromMinutes(1);
        }

        if (a.GetType().IsValueType || a is string || a is Type)
        {
            return a.Equals(b);
        }

        // Two new objects of a type with nothing set (a default easing, an empty collection).
        return a.GetType() == b.GetType() && a is not AvaloniaObject && a is not IEnumerable && a.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public).All(p => p.GetIndexParameters().Length > 0 || p.SetMethod is not { IsPublic: true });
    }

    private int TypeId(Type type) => this.surface.Id("type", Surface.TypeName(type));

    private int PropertyId(AvaloniaProperty property) =>
        this.surface.Id("property", this.propertyName.TryGetValue(property, out var name) ? name
            : throw new ThemeException($"the property {property.OwnerType.Name}.{property.Name} has no public static field"));

    // Static data (geometry commands, icon drawings): a span over the DLL's read-only data, read in place by the host.
    private string Data(byte[] bytes)
    {
        var name = "D" + this.dataCount++;
        this.data.AppendLine();
        this.data.Append($"    private static ReadOnlySpan<byte> {name} => new byte[] {{ ");
        for (var i = 0; i < bytes.Length; ++i)
        {
            if (i > 0)
            {
                this.data.Append(i % 32 == 0 ? ",\n        " : ", ");
            }

            this.data.Append(bytes[i]);
        }

        this.data.AppendLine(" };");
        return $"(byte*){name}.Pointer, {name}.Length";
    }

    public static string Str(string text)
    {
        var builder = new StringBuilder(text.Length + 12);
        builder.Append("S(h, \"");
        foreach (var c in text)
        {
            switch (c)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                default:
                    if (c < 32 || c > 126)
                    {
                        builder.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(c);
                    }

                    break;
            }
        }

        return builder.Append("\")").ToString();
    }

    // The text a font family was made from, which its constructor takes back as the same family. FontFamily.ToString()
    // is not it: a family of several names ("Segoe UI Variable Text, Segoe UI") gives its composite key and its names
    // ("compositefont:Segoe UI Variable Text, Segoe UI#Segoe UI Variable Text, Segoe UI"), which the constructor reads as
    // three families, the first two found nowhere. That key's source is "compositefont:" and the text; a family of one
    // font file, its absolute source and the name ("avares://...#Name"); one installed family, its name. A family whose
    // file is relative to a base address cannot be made from text alone: refused, as is any text that makes another family.
    private static string FamilyText(FontFamily family)
    {
        var text = family.Key switch
        {
            null => family.Name,
            { Source: { Scheme: FontManager.CompositeFontScheme } source } => source.OriginalString[(FontManager.CompositeFontScheme.Length + 1)..],
            { BaseUri: null, Source: { IsAbsoluteUri: true } source } => source.OriginalString + "#" + family.Name,
            _ => null,
        };

        return text is not null && new FontFamily(text) == family ? text
            : throw new ThemeException($"the font family {family} cannot be made again from its name alone");
    }

    // The text TransformOperations.Parse reads for operations (angles in radians, lengths in px), checked by parsing it back.
    private static string TransformText(TransformOperations operations)
    {
        static string N(double value) => value.ToString("R", CultureInfo.InvariantCulture);
        var parts = new List<string>();
        foreach (var operation in operations.Operations)
        {
            parts.Add(operation.Type switch
            {
                TransformOperation.OperationType.Identity => "none",
                TransformOperation.OperationType.Translate => $"translate({N(operation.Data.Translate.X)}px, {N(operation.Data.Translate.Y)}px)",
                TransformOperation.OperationType.Scale => $"scale({N(operation.Data.Scale.X)}, {N(operation.Data.Scale.Y)})",
                TransformOperation.OperationType.Rotate => $"rotate({N(operation.Data.Rotate.Angle)}rad)",
                TransformOperation.OperationType.Skew => $"skew({N(operation.Data.Skew.X)}rad, {N(operation.Data.Skew.Y)}rad)",
                TransformOperation.OperationType.Matrix => $"matrix({N(operation.Matrix.M11)}, {N(operation.Matrix.M12)}, {N(operation.Matrix.M21)}, {N(operation.Matrix.M22)}, {N(operation.Matrix.M31)}, {N(operation.Matrix.M32)})",
                _ => throw new ThemeException($"the transform operation {operation.Type} is not supported"),
            });
        }

        var text = string.Join(' ', parts);
        return TransformOperations.Parse(text).Value == operations.Value && TransformOperations.Parse(text).Operations.Count == operations.Operations.Count ? text
            : throw new ThemeException($"the transform operations {text} cannot be made again from their text");
    }

    private static string Double(double value) =>
        // The theme's core library has no Double members: infinities and NaN as constant expressions.
        double.IsPositiveInfinity(value) ? "(1.0 / 0.0)"
        : double.IsNegativeInfinity(value) ? "(-1.0 / 0.0)"
        : double.IsNaN(value) ? "(0.0 / 0.0)"
        : value.ToString("R", CultureInfo.InvariantCulture) is var text && (text.Contains('.') || text.Contains('E')) ? text : text + ".0";

    /// <summary>A function's body: its locals, and the objects it made (each made once, referred to by its local).</summary>
    public sealed class Body(Emitter emitter, object? root)
    {
        private int locals;

        // How many locals the function has so far.
        public int Locals => this.locals;

        public object? Root { get; } = root;

        // A deferred entry's function: its parameter is the dictionary holding the entry.
        public bool HasOwner { get; init; }

        // A template's function: the names it registers are its template's.
        public bool IsTemplate { get; init; }

        public StringBuilder Code { get; } = new();

        public Dictionary<object, string> Made { get; } = new(ReferenceEqualityComparer.Instance);

        public Emitter Emitter { get; } = emitter;

        public string Let(string expression)
        {
            var name = "v" + this.locals++;
            this.Line($"var {name} = {expression};");
            return name;
        }

        public string Remember(object value, string local)
        {
            this.Made[value] = local;
            return local;
        }

        public void Line(string line) => this.Code.Append("        ").AppendLine(line);
    }
}
