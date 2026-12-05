namespace ShareX.ThemeCompiler;

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Core;
using Avalonia.Input;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Markup.Xaml.Templates;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;

internal sealed partial class Emitter
{
    // The theme's icons: ShareX.Icons.Icons (ShareX.Roslyn/Icons, from its SVG files), each image the resource Icon.<Name>. The
    // images are ordinary Avalonia objects (drawings, geometries, brushes: made by the theme's own icon reader in the
    // theme's assembly), walked as any other, with nothing icon-specific in the DLL or in ShareX.
    private void ReadIcons(Assembly theme)
    {
        if (theme.GetType("ShareX.Icons.Icons") is not { } icons)
        {
            return;
        }

        foreach (var property in icons.GetProperties(BindingFlags.Public | BindingFlags.Static).OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            if (property.PropertyType == typeof(DrawingImage))
            {
                this.iconOf[(DrawingImage)property.GetValue(null)!] = "Icon." + property.Name;
            }
        }
    }

    // Every Avalonia property, named by its public static field (its owner's first, when several hold it).
    private void ReadProperties()
    {
        var fields = new List<(AvaloniaProperty Property, FieldInfo Field)>();
        foreach (var type in this.PublicTypes())
        {
            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (typeof(AvaloniaProperty).IsAssignableFrom(field.FieldType) && field.GetValue(null) is AvaloniaProperty property)
                {
                    fields.Add((property, field));
                }
            }
        }

        foreach (var (property, field) in fields.OrderBy(f => f.Field.DeclaringType == f.Property.OwnerType ? 0 : 1).ThenBy(f => f.Field.DeclaringType!.FullName, StringComparer.Ordinal).ThenBy(f => f.Field.Name, StringComparer.Ordinal))
        {
            this.propertyName.TryAdd(property, Surface.TypeName(field.DeclaringType!) + "." + field.Name);
        }

        var registered = (IDictionary)typeof(AvaloniaPropertyRegistry).GetField("_properties", Instance)!.GetValue(AvaloniaPropertyRegistry.Instance)!;
        foreach (DictionaryEntry entry in registered)
        {
            this.properties.Add((AvaloniaProperty)entry.Value!);
        }

        this.properties.Sort((a, b) => string.CompareOrdinal(a.OwnerType.FullName + "." + a.Name, b.OwnerType.FullName + "." + b.Name));
    }

    // Public statics of reference types (converters, gestures, cached brushes...): a theme's {x:Static} values, which
    // the host gets by id rather than make again.
    private void ReadStatics(Assembly theme)
    {
        var found = new List<(object Value, string Name)>();
        foreach (var type in this.PublicTypes())
        {
            if (type.IsGenericTypeDefinition || type.FullName == "ShareX.Icons.Icons")
            {
                continue;
            }

            foreach (var member in type.GetMembers(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                object? value = null;
                try
                {
                    value = member switch
                    {
                        FieldInfo field when !field.FieldType.IsValueType && !typeof(AvaloniaProperty).IsAssignableFrom(field.FieldType) && !field.FieldType.Name.Contains("RoutedEvent") => field.GetValue(null),
                        PropertyInfo { GetMethod.IsPublic: true, SetMethod: null } property when property.GetIndexParameters().Length == 0 && !property.PropertyType.IsValueType => property.GetValue(null),
                        _ => null,
                    };
                }
                catch (Exception exception) when (exception is TargetInvocationException or InvalidOperationException or NotSupportedException or TypeInitializationException)
                {
                }

                if (value is not null and not string and not Type && !value.GetType().IsValueType)
                {
                    found.Add((value, Surface.TypeName(type) + "." + member.Name));
                }

                // A struct's own named values (WindowTransparencyLevel.Blur): matched by equality.
                var memberType = member switch
                {
                    FieldInfo { IsInitOnly: true } field => field.FieldType,
                    PropertyInfo { SetMethod: null } property when property.GetIndexParameters().Length == 0 => property.PropertyType,
                    _ => null,
                };
                if (type.IsValueType && !type.IsEnum && memberType == type)
                {
                    var named = member is FieldInfo field ? field.GetValue(null) : ((PropertyInfo)member).GetValue(null);
                    if (!this.valueStatics.TryGetValue(type, out var list))
                    {
                        this.valueStatics[type] = list = [];
                    }

                    list.Add((named!, Surface.TypeName(type) + "." + member.Name));
                }
            }
        }

        foreach (var (value, name) in found.OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            this.staticOf.TryAdd(value, name);
        }
    }

    private IEnumerable<Type> PublicTypes()
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies().OrderBy(a => a.GetName().Name, StringComparer.Ordinal))
        {
            var name = assembly.GetName().Name ?? string.Empty;
            if (!name.StartsWith("Avalonia", StringComparison.Ordinal) && !name.StartsWith("ShareX", StringComparison.Ordinal))
            {
                continue;
            }

            Type[] types;
            try
            {
                types = assembly.GetExportedTypes();
            }
            catch (Exception exception) when (exception is ReflectionTypeLoadException or FileNotFoundException or NotSupportedException)
            {
                continue;
            }

            foreach (var type in types.OrderBy(t => t.FullName, StringComparer.Ordinal))
            {
                yield return type;
            }
        }
    }

    // A selector: its chain made again through Avalonia's Selectors (the host's Selector op).
    private string Selector(Body body, Selector selector)
    {
        var previous = Field(selector, "_previous", "_parent") is Selector before ? this.Selector(body, before) : "0";
        switch (selector.GetType().Name)
        {
            case "NestingSelector":
                return body.Let("h->Selector(0, 0, 0, 0)");
            case "TemplateSelector":
                return body.Let($"h->Selector({previous}, 1, 0, 0)");
            case "ChildSelector":
                return body.Let($"h->Selector({previous}, 2, 0, 0)");
            case "DescendantSelector":
                return body.Let($"h->Selector({previous}, 3, 0, 0)");
            case "TypeNameAndClassSelector":
            {
                var current = previous;
                if (Field(selector, "_targetType") is Type target)
                {
                    var concrete = (bool)selector.GetType().GetProperty("IsConcreteType")!.GetValue(selector)!;
                    current = body.Let($"h->Selector({current}, {(concrete ? 4 : 5)}, h->Type({this.TypeId(target)}), 0)");
                }

                if (Field(selector, "_classes") is IList<string> classes)
                {
                    foreach (var name in classes)
                    {
                        current = body.Let($"h->Selector({current}, 6, {Str(name)}, 0)");
                    }
                }

                if (selector.GetType().GetProperty("Name")!.GetValue(selector) is string id)
                {
                    current = body.Let($"h->Selector({current}, 7, {Str(id)}, 0)");
                }

                return current;
            }

            case "NotSelector":
                return body.Let($"h->Selector({previous}, 8, {this.Selector(body, (Selector)Field(selector, "_argument")!)}, 0)");
            case "OrSelector":
            {
                var list = ((IEnumerable)Field(selector, "_selectors")!).Cast<Selector>().ToList();
                var current = this.Selector(body, list[0]);
                for (var i = 1; i < list.Count; ++i)
                {
                    current = body.Let($"h->Selector({current}, 9, {this.Selector(body, list[i])}, 0)");
                }

                return current;
            }

            case "PropertyEqualsSelector":
                return body.Let($"h->Selector({previous}, 10, {this.Value(body, Field(selector, "_property"))}, {this.Value(body, Field(selector, "_value"))})");
            case "NthChildSelector":
            case "NthLastChildSelector":
            {
                var op = selector.GetType().Name == "NthChildSelector" ? 11 : 12;
                return body.Let($"h->Selector({previous}, {op}, {Field(selector, "_step")}, {Field(selector, "_offset")})");
            }

            default:
                throw new ThemeException($"the selector {selector} ({selector.GetType().Name}) is not supported");
        }
    }

    private static object? Field(object target, params string[] names)
    {
        for (var type = target.GetType(); type is not null; type = type.BaseType)
        {
            foreach (var name in names)
            {
                if (type.GetField(name, Instance | BindingFlags.DeclaredOnly) is { } field)
                {
                    return field.GetValue(target);
                }
            }
        }

        return null;
    }

    // The kinds of template the host makes (Theming/ThemeHost.cs, Template), by type.
    private static int? TemplateKind(object value) => TemplateKind(value.GetType());

    private static int? TemplateKind(Type type) => type.FullName switch
    {
        "Avalonia.Markup.Xaml.Templates.ControlTemplate" => 0,
        "Avalonia.Markup.Xaml.Templates.DataTemplate" => 1,
        "Avalonia.Markup.Xaml.Templates.ItemsPanelTemplate" => 2,
        "Avalonia.Markup.Xaml.Templates.FocusAdornerTemplate" => 3,
        "Avalonia.Markup.Xaml.Templates.Template" => 4,
        "Avalonia.Markup.Xaml.Templates.WindowDrawnDecorationsTemplate" => 5,
        _ => type.Namespace == "Avalonia.Markup.Xaml.Templates" && type.GetProperty("Content") is not null
            ? throw new ThemeException($"the template type {type.Name} is not supported")
            : null,
    };

    // A template: instantiated here (its content built, against no parent), its tree walked into a function the host
    // calls each time the template is applied; the template object itself made by the host with that function.
    private string Template(Body body, object template, int kind)
    {
        ++this.templateCount;
        var content = template.GetType().GetProperty("Content")!.GetValue(template);
        var resultType = kind switch
        {
            5 => typeof(Control).Assembly.GetType("Avalonia.Controls.Chrome.WindowDrawnDecorationsContent", true)!,
            _ => typeof(Control),
        };
        var load = typeof(TemplateContent).GetMethods().Single(m => m.Name == "Load" && m.IsGenericMethodDefinition).MakeGenericMethod(resultType);
        var result = load.Invoke(null, [content]) ?? throw new ThemeException($"a {template.GetType().Name} without content is not supported");
        var root = result.GetType().GetProperty("Result")!.GetValue(result)!;
        // Inside a template, a template's names are a child scope of the outer's; elsewhere the scope it would be a child
        // of (a dictionary's) names nothing, and a scope of its own is the same.
        var childScope = body.IsTemplate && content is not null && Field(content, "_parentNameScope") is not null ? 1 : 0;
        var function = this.Function("T", "nint parent", root, out _);
        var made = body.Remember(template, body.Let($"h->Template({kind}, &{function}, {childScope})"));
        this.Members(body, template, made);
        return made;
    }

    // {DynamicResource}: its key, the priority and theme variant the XAML gave it, and its anchor (the dictionary or style
    // it was written in, when its target is not a control).
    private string DynamicResource(Body body, DynamicResourceExtension dynamic)
    {
        var priority = (BindingPriority)Field(dynamic, "_priority")!;
        var variant = VariantCode(Field(dynamic, "_themeVariant") as ThemeVariant);
        var anchor = Field(dynamic, "_anchor") switch
        {
            null => "0",
            var target when body.Made.TryGetValue(target, out var local) => local,
            ResourceDictionary when body.HasOwner => "owner",
            var target => throw new ThemeException($"DynamicResource {dynamic.ResourceKey}: its anchor ({target.GetType().Name}) is not among the objects made with it"),
        };
        return body.Let($"h->DynamicResource({this.Key(body, dynamic.ResourceKey!)}, {(int)priority}, {anchor}, {variant})");
    }

    // A compiled binding's path, step by step (the host's CompiledBindingPathBuilder).
    private string Path(Body body, CompiledBindingPath path)
    {
        var builder = body.Let("h->PathStart()");

        // The type the previous property gave: a CLR property of a value type (Bounds.Height) is one of several types' getters
        // in the XAML compiler's helpers, and it is the previous property's type's.
        Type? previous = null;
        var elements = (IEnumerable)typeof(CompiledBindingPath).GetProperty("Elements", Instance)!.GetValue(path)!;
        foreach (var element in elements)
        {
            var type = element.GetType();
            var name = type.Name;
            switch (name)
            {
                case "NotExpressionPathElement":
                    body.Line($"h->PathStep({builder}, 0, 0, 0);");
                    break;
                case "SelfPathElement":
                    body.Line($"h->PathStep({builder}, 1, 0, 0);");
                    break;
                case "TemplatedParentPathElement":
                    body.Line($"h->PathStep({builder}, 2, 0, 0);");
                    break;
                case "AncestorPathElement":
                case "VisualAncestorPathElement":
                {
                    var ancestor = (Type?)type.GetProperty("AncestorType")!.GetValue(element);
                    var level = (int)type.GetProperty("Level")!.GetValue(element)!;
                    var typeCode = ancestor is null ? "0" : $"h->Type({this.TypeId(ancestor)})";
                    body.Line($"h->PathStep({builder}, {(name == "AncestorPathElement" ? 3 : 4)}, {typeCode}, {level});");
                    break;
                }

                case "ElementNameElement":
                    body.Line($"h->PathStep({builder}, 5, {Str((string)type.GetProperty("Name")!.GetValue(element)!)}, 0);");
                    break;
                case "PropertyElement":
                case "TypedPropertyElement`2":
                {
                    var info = (IPropertyInfo)type.GetProperty("Property")!.GetValue(element)!;
                    var acceptsNull = (bool)type.GetProperty("AcceptsNull")!.GetValue(element)! ? 1 : 0;
                    var factory = ((Delegate)type.GetProperty("AccessorFactory")!.GetValue(element)!).Method.Name;
                    if (info is AvaloniaProperty property)
                    {
                        if (factory != "CreateAvaloniaPropertyAccessor")
                        {
                            throw new ThemeException($"a binding path's Avalonia property {property.Name} read by {factory} is not supported");
                        }

                        previous = property.PropertyType;
                        body.Line($"h->PathStep({builder}, 6, h->Property({this.PropertyId(property)}), {acceptsNull});");
                    }
                    else
                    {
                        if (factory != "CreateInpcPropertyAccessor")
                        {
                            throw new ThemeException($"a binding path's property {info.Name} read by {factory} is not supported");
                        }

                        var (owner, propertyName) = ClrProperty(info, previous);
                        previous = info.PropertyType;
                        body.Line($"h->PathStep({builder}, 7, {acceptsNull}, {this.surface.Id("path", owner, propertyName)});");
                    }

                    break;
                }

                case "MethodAsCommandElement":
                {
                    var execute = (Delegate)type.GetProperty("ExecuteMethod")!.GetValue(element)!;
                    var method = (string)type.GetProperty("MethodName")!.GetValue(element)!;
                    var canExecute = type.GetProperty("CanExecuteMethod")!.GetValue(element) is not null;
                    var depends = (ICollection<string>)type.GetProperty("DependsOnProperties")!.GetValue(element)!;
                    if (canExecute || depends.Count > 0)
                    {
                        throw new ThemeException($"a command binding to {method} with a CanExecute method or dependencies is not supported");
                    }

                    body.Line($"h->PathStep({builder}, 8, {Str(method)}, {this.surface.Id("command", TrampolineType(execute.Method.Name), method)});");
                    break;
                }

                case "TypeCastPathElement":
                case "TypeCastPathElement`1":
                    body.Line($"h->PathStep({builder}, 9, h->Type({this.TypeId((Type)type.GetProperty("Type")!.GetValue(element)!)}), 0);");
                    break;
                default:
                    throw new ThemeException($"the binding path step {name} is not supported");
            }
        }

        return body.Let($"h->PathEnd({builder})");
    }

    // A type by its full name, among the assemblies loaded here.
    private static Type FindType(string name) =>
        AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetType(name, false)).FirstOrDefault(found => found is not null)
            ?? throw new ThemeException($"the type {name} is not loaded");

    // A CLR property in a compiled binding: its type, from the typed info's source type or the getter the XAML compiler
    // generated ("Namespace.Type,Assembly.Property!Getter"), and its name.
    private static (Type Owner, string Name) ClrProperty(IPropertyInfo info, Type? previous)
    {
        var type = info.GetType();
        if (type.IsGenericType)
        {
            return (type.GetGenericArguments()[0], info.Name);
        }

        // The getter: a delegate, or a function pointer into the XAML compiler's helpers.
        var getter = Field(info, "_getter", "<Getter>k__BackingField") switch
        {
            Delegate function => function.Method.Name,
            nint when Field(info, "_helperType") is Type helpers => GetterOwner(helpers, info, previous),
            _ => null,
        };
        if (getter?.Split('!')[0] is { } path && path.LastIndexOf('.') is > 0 and var dot)
        {
            return (FindType(path[..dot].Split(',')[0]), info.Name);
        }

        var fields = string.Join(", ", info.GetType().GetFields(Instance).Select(f => $"{f.Name}={(f.GetValue(info) is Delegate d ? d.Method.DeclaringType + "::" + d.Method.Name : f.GetValue(info))}"));
        throw new ThemeException($"the binding path's property {info.Name} ({info.GetType().Name}: {fields}) cannot be traced to its type");
    }

    // A property's getter among the XAML compiler's helpers (their names compacted): the property its IL reads, found by
    // the name and type the info has (an error when two types' properties would fit).
    private static string GetterOwner(Type helpers, IPropertyInfo info, Type? previous)
    {
        var owners = new HashSet<Type>();
        foreach (var method in helpers.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
        {
            if (method.ReturnType != typeof(object) || method.GetParameters() is not [{ ParameterType: var parameter }] || parameter != typeof(object)
                || method.GetMethodBody()?.GetILAsByteArray() is not { } il)
            {
                continue;
            }

            for (var i = 0; i + 4 < il.Length; ++i)
            {
                if (il[i] is not (0x28 or 0x6F))
                {
                    continue;
                }

                try
                {
                    if (method.Module.ResolveMethod(BitConverter.ToInt32(il, i + 1)) is MethodInfo { IsSpecialName: true } called
                        && called.Name == "get_" + info.Name && called.ReturnType == info.PropertyType)
                    {
                        owners.Add(called.DeclaringType!);
                    }
                }
                catch (ArgumentException)
                {
                }
            }
        }

        if (owners.Count > 1 && previous is not null && owners.Contains(previous))
        {
            owners.RemoveWhere(owner => owner != previous);
        }

        return owners.Count == 1 ? Surface.TypeName(owners.First()) + "." + info.Name
            : throw new ThemeException($"the binding path's property {info.Name} cannot be traced to one type ({string.Join(", ", owners)})");
    }

    // A method bound as a command: its type, from the trampoline the XAML compiler generated
    // ("Assembly:Namespace.Type+Method_0!CommandExecuteTrampoline").
    private static Type TrampolineType(string trampoline)
    {
        var start = trampoline.IndexOf(':') + 1;
        var end = trampoline.LastIndexOf('+');
        return end > start ? FindType(trampoline[start..end]) : throw new ThemeException($"the command trampoline {trampoline} cannot be traced to its type");
    }

    // {t:Accent} and {t:AccentShadow} (the theme's own authoring types, ShareX.ThemeCore/Authoring/Accent.cs): bindings to
    // the app's accent color and variant. They are not made by ShareX: each distinct one is a cell the theme DLL keeps by
    // number (ShareX only holds the value: ThemeHost.CellBinding), and its formula (a kind byte, the cell, then the steps,
    // each a kind byte, w k a or m, and its amount as a double) is data the DLL computes from, with arithmetic of its
    // own, whenever ShareX tells it the accent or the variant changed (its ShareXThemeAccent export).
    private string? Accent(Body body, BindingBase binding)
    {
        var source = Find(binding, 6);
        if (source is null)
        {
            return null;
        }

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var kind = source.GetType().Name == "AccentColors" ? 0 : 1;
        if (kind == 0)
        {
            Steps(writer, source.GetType().GetProperty("Blend")!.GetValue(source)!);
        }
        else
        {
            Steps(writer, source.GetType().GetProperty("Light")!.GetValue(source)!);
            Steps(writer, source.GetType().GetProperty("Dark")!.GetValue(source)!);
            writer.Write((double)source.GetType().GetProperty("Blur")!.GetValue(source)!);
            writer.Write((double)source.GetType().GetProperty("Spread")!.GetValue(source)!);
        }

        writer.Flush();
        var payload = stream.ToArray();
        var key = kind + ":" + Convert.ToHexString(payload);
        if (!this.accentCells.TryGetValue(key, out var cell))
        {
            cell = this.accentCells.Count;
            this.accentCells[key] = cell;
            this.accentEntries.Add([(byte)kind, .. BitConverter.GetBytes(cell), .. payload]);
        }

        return body.Let($"h->CellBinding({cell}, {kind})");

        static object? Find(object target, int depth)
        {
            if (target.GetType().Namespace == "ShareX.Themes.Authoring" && target.GetType().Name is "AccentColors" or "AccentShadows")
            {
                return target;
            }

            if (depth == 0)
            {
                return null;
            }

            for (var type = target.GetType(); type is not null && type != typeof(object); type = type.BaseType)
            {
                foreach (var field in type.GetFields(Instance | BindingFlags.DeclaredOnly))
                {
                    if (!field.FieldType.IsValueType && field.GetValue(target) is { } inner && Find(inner, depth - 1) is { } found)
                    {
                        return found;
                    }
                }
            }

            return null;
        }

        static void Steps(BinaryWriter writer, object blend)
        {
            var steps = (Array)(blend.GetType().GetProperty("Steps")!.GetValue(blend) ?? Array.Empty<object>());
            writer.Write((byte)steps.Length);
            foreach (var step in steps)
            {
                writer.Write((byte)(char)step.GetType().GetProperty("Kind")!.GetValue(step)!);
                writer.Write((double)step.GetType().GetProperty("Amount")!.GetValue(step)!);
            }
        }
    }

    // A struct or an immutable object made by a constructor of the surface from numbers.
    private static (string Spec, double[] Arguments)? Ctor(object value) => value switch
    {
        Thickness t => ("Avalonia.Thickness(System.Double,System.Double,System.Double,System.Double)", [t.Left, t.Top, t.Right, t.Bottom]),
        CornerRadius c => ("Avalonia.CornerRadius(System.Double,System.Double,System.Double,System.Double)", [c.TopLeft, c.TopRight, c.BottomRight, c.BottomLeft]),
        Point p => ("Avalonia.Point(System.Double,System.Double)", [p.X, p.Y]),
        Size s => ("Avalonia.Size(System.Double,System.Double)", [s.Width, s.Height]),
        Vector v => ("Avalonia.Vector(System.Double,System.Double)", [v.X, v.Y]),
        Rect r => ("Avalonia.Rect(System.Double,System.Double,System.Double,System.Double)", [r.X, r.Y, r.Width, r.Height]),
        RelativePoint p => ("Avalonia.RelativePoint(System.Double,System.Double,Avalonia.RelativeUnit)", [p.Point.X, p.Point.Y, (int)p.Unit]),
        RelativeRect r => ("Avalonia.RelativeRect(System.Double,System.Double,System.Double,System.Double,Avalonia.RelativeUnit)", [r.Rect.X, r.Rect.Y, r.Rect.Width, r.Rect.Height, (int)r.Unit]),
        RelativeScalar s => ("Avalonia.RelativeScalar(System.Double,Avalonia.RelativeUnit)", [s.Scalar, (int)s.Unit]),
        GridLength g => ("Avalonia.Controls.GridLength(System.Double,Avalonia.Controls.GridUnitType)", [g.Value, (int)g.GridUnitType]),
        TimeSpan t => ("System.TimeSpan(System.Int64)", [t.Ticks]),
        Cursor cursor when Enum.TryParse<StandardCursorType>(cursor.ToString(), out var standard) => ("Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType)", [(int)standard]),
        Color c => ("Avalonia.Media.Color(System.Byte,System.Byte,System.Byte,System.Byte)", [c.A, c.R, c.G, c.B]),
        Matrix m when m.M13 == 0 && m.M23 == 0 && m.M33 == 1 => ("Avalonia.Matrix(System.Double,System.Double,System.Double,System.Double,System.Double,System.Double)", [m.M11, m.M12, m.M21, m.M22, m.M31, m.M32]),
        ImmutableSolidColorBrush b when new ImmutableSolidColorBrush(b.Color.ToUInt32()) is var made && made.Opacity == b.Opacity && b.Transform is null && made.TransformOrigin == b.TransformOrigin
            =>("Avalonia.Media.Immutable.ImmutableSolidColorBrush(System.UInt32)", [b.Color.ToUInt32()]),
        _ => null,
    };
}
