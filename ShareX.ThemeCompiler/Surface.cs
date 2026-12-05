namespace ShareX.ThemeCompiler;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;

/// <summary>
/// ShareX's theme surface, as the ShareX assembly the theme is compiled for has it: the types, properties, members, enums,
/// constructors, statics, binding paths and commands its host table makes and sets by id (the id of an entry: a hash of
/// its kind and spec, which ShareX's source generator, ShareX.Roslyn/ThemeSurface, writes with every entry into
/// <c>ThemeSurfaceMap.Entries</c>, read here). Nothing depends on a theme: what the theme needs and the surface lacks is
/// collected, in the entries' syntax, and fails the build.
/// </summary>
internal sealed class Surface
{
    private readonly Dictionary<string, Dictionary<string, int>> ids = new(StringComparer.Ordinal);
    private readonly HashSet<string> missingSet = new(StringComparer.Ordinal);

    public List<string> Missing { get; } = [];

    /// <summary>The surface's hash, which the theme DLL exports (ShareXThemeSurface) and ShareX checks at start.</summary>
    public uint Hash { get; private set; }

    public static Surface Load(Assembly ShareX)
    {
        var surface = new Surface();
        var map = ShareX.GetType("ShareX.AvaloniaUI.Theming.ThemeSurfaceMap");
        var entries = map?.GetField("Entries")?.GetRawConstantValue() as string ?? string.Empty;
        surface.Hash = map?.GetField("Hash")?.GetRawConstantValue() as uint? ?? 0;
        foreach (var raw in entries.Split('\n'))
        {
            // kind, spec, id
            var first = raw.IndexOf(' ');
            var last = raw.LastIndexOf(' ');
            if (first <= 0 || last <= first)
            {
                continue;
            }

            var kind = raw[..first];
            if (!surface.ids.TryGetValue(kind, out var specs))
            {
                surface.ids[kind] = specs = new Dictionary<string, int>(StringComparer.Ordinal);
            }

            specs[raw[(first + 1)..last]] = int.Parse(raw.AsSpan(last + 1), NumberStyles.Integer, CultureInfo.InvariantCulture);
        }

        if (surface.ids.Count == 0)
        {
            throw new InvalidOperationException("ShareX's assembly has no theme surface (ShareX.AvaloniaUI.Theming.ThemeSurfaceMap).");
        }

        return surface;
    }

    /// <summary>The id of an entry; a missing one is noted (and 0 returned: the build fails).</summary>
    public int Id(string kind, string spec)
    {
        if (this.ids.TryGetValue(kind, out var specs) && specs.TryGetValue(spec, out var id))
        {
            return id;
        }

        this.Lack(kind, spec);
        return 0;
    }

    /// <summary>
    /// The id of a member of a type: the entry of the type itself, else of the nearest base type that has it (an entry is
    /// written for the type that declares a member, or for the public type that inherits it from one that is not public).
    /// </summary>
    public int Id(string kind, Type type, string member)
    {
        var specs = this.ids.TryGetValue(kind, out var found) ? found : null;
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.FullName is not null && specs is not null && specs.TryGetValue(TypeName(current) + "." + member, out var id))
            {
                return id;
            }
        }

        this.Lack(kind, TypeName(type) + "." + member);
        return 0;
    }

    private void Lack(string kind, string spec)
    {
        var line = kind + " " + spec;
        if (this.missingSet.Add(line))
        {
            this.Missing.Add(line);
        }
    }

    /// <summary>
    /// A type's name as the surface writes it: namespace, nested types after '+', a generic type's arguments in angle
    /// brackets (Avalonia.Collections.AvaloniaList&lt;System.Double&gt;).
    /// </summary>
    public static string TypeName(Type type)
    {
        if (type.IsGenericType && !type.IsGenericTypeDefinition)
        {
            var definition = type.GetGenericTypeDefinition().FullName!;
            return definition[..definition.IndexOf('`')] + "<" + string.Join(",", Array.ConvertAll(type.GetGenericArguments(), TypeName)) + ">";
        }

        return type.FullName ?? throw new ThemeException($"the type {type} cannot be named in the theme surface");
    }
}
