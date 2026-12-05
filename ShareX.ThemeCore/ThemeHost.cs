namespace ShareX.Themes;

/// <summary>
/// The host's table, as a theme DLL sees it (ShareX's side: Theming/ThemeHost.cs, the same layout): the operations that
/// make and set the Avalonia objects a theme is made of, generic Avalonia construction and nothing a theme knows. They
/// run in ShareX, which makes the objects in its own runtime and hands back handles; the theme passes handles, numbers,
/// its static data, and ids of ShareX's theme surface (generated at ShareX's build from the public surface of Avalonia and of
/// ShareX's views: types, properties, members, enums, constructors, statics...; an id is a hash of the entry's name). A
/// handle lives until the call into the theme returns (ShareXCreateTheme, a deferred entry's function, a template's build,
/// ShareXThemeAccent); 0 is null. The theme compiler (ShareX.ThemeCompiler) writes the calls; nobody writes them by hand. The
/// calls make no GC transition: this side has no runtime (ShareX's side enters its own, UnmanagedCallersOnly).
/// </summary>
public unsafe struct ThemeHost
{
    // Values: a string; a number (kind 0 double, 1 float, 2 int, 3 bool, 4 long, 5 uint, 6 byte); an enum's value; a
    // constructor (structs, immutable objects) from up to six numbers; a static; a type; an Avalonia property.
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<char*, int, nint> Str;
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<int, double, nint> Number;
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<int, int, nint> Enum;
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<int, double, double, double, double, double, double, nint> Ctor;
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<int, nint> Static;
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<int, nint> Type;
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<int, nint> Property;

    // Objects: made (new T(), its initialization begun), initialized, an Avalonia property set at a priority or bound, a
    // CLR property set, added to a collection property, to itself (a list), to an Avalonia property's collection; named
    // (in the template's name scope); an array made and set.
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<int, nint> New;
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<nint, void> EndInit;
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<nint, int, nint, int, void> Set;
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<nint, int, nint, void> Bind;
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<nint, int, nint, void> SetMember;
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<nint, int, nint, void> Add;
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<nint, int, nint, void> AddItem;
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<nint, int, nint, void> AddTo;
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<nint, nint, void> Name;
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<int, int, nint> NewArray;
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<nint, int, int, nint, void> ArraySet;

    // Resources: a dictionary (its capacity), an entry, a deferred entry (its function called with the dictionary when
    // first looked up), a theme dictionary (0 Light, 1 Dark, 2 Default), and one of the theme's own resources (by key).
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<int, nint> Dictionary;
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<nint, nint, nint, void> Entry;
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<nint, nint, delegate* unmanaged[Stdcall]<ThemeHost*, nint, nint>, void> Deferred;
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<nint, int, nint> ThemeDictionary;
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<nint, nint> Resource;

    // A selector step after the previous one (Avalonia's Selectors: 0 nesting, 1 template, 2 child, 3 descendant, 4 type,
    // 5 is, 6 class, 7 name, 8 not, 9 or, 10 property equals, 11 nth child, 12 nth last child).
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<nint, int, nint, nint, nint> Selector;

    // A template (0 control, 1 data, 2 items panel, 3 focus adorner, 4 control, 5 window decorations): its function builds
    // its tree each time it is applied, in a name scope of its own (or a child of the current one).
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<int, delegate* unmanaged[Stdcall]<ThemeHost*, nint, nint>, int, nint> Template;

    // Bindings: a dynamic resource (key, priority, anchor, theme variant or -1), a compiled binding's path (steps: 0 not, 1
    // self, 2 templated parent, 3 ancestor, 4 visual ancestor, 5 element name, 6 Avalonia property, 7 CLR property, 8
    // method as command, 9 type cast), a binding's default anchor.
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<nint, int, nint, int, nint> DynamicResource;
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<nint> PathStart;
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<nint, int, nint, int, void> PathStep;
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<nint, nint> PathEnd;
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<nint, nint, void> BindingAnchor;

    // Values the theme keeps by number (a cell, kind 0 a color, 1 box shadows): a binding that follows it, and the value set
    // (a handle, as made by Ctor or BoxShadow); a binding made before the first set follows from it. How a theme follows
    // the app's accent (ShareXThemeAccent): ShareX holds the values, the theme computes them.
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<int, int, nint> CellBinding;
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<int, int, nint, void> CellSet;

    // Drawing: a box shadow; a geometry from its recorded commands (path data, whose format the theme compiler writes).
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<double, double, double, double, uint, int, nint> BoxShadow;
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<byte*, int, nint> Geometry;

    // An object made from its name by its constructor of one string (a FontFamily: "Segoe UI Variable Text, Segoe UI").
    public delegate* unmanaged[Stdcall, SuppressGCTransition]<int, nint, nint> Text;
}
