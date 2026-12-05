namespace ShareX.AvaloniaUI.Theming;

using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Markup.Xaml.MarkupExtensions.CompiledBindings;
using Avalonia.Markup.Xaml.Templates;
using Avalonia.Media;
using Avalonia.Styling;

using MarkupTemplate = Avalonia.Markup.Xaml.Templates.Template;

/// <summary>
/// The host side of a theme DLL (ShareX.ThemeCore/ThemeHost.cs, the same layout): the operations its compiled code calls
/// to make the theme's objects here, in ShareX's runtime and heap: generic Avalonia construction only, by the ids of
/// ShareX's theme surface (<see cref="ThemeSurface"/>, generated at ShareX's build from the public surface of Avalonia and of
/// ShareX's views: switches over the ids, which are hashes of the names; no reflection, no lookup by name). Nothing here
/// knows a theme. An object made for the theme is handed back as a handle, its index in a stack of slots; the handles
/// made during a call into the theme (ShareXCreateTheme, a deferred entry's function, a template's build, the accent's
/// notification) are released when it returns, what it returned being held by the objects that keep it. On the UI
/// thread only.
/// </summary>
internal static unsafe class ThemeHost
{
    // The variants a theme names by number (the theme compiler's VariantCode): Avalonia's three, and ShareX's own, which inherit
    // Light and Dark.
    private static readonly ThemeVariant[] Variants = [ThemeVariant.Light, ThemeVariant.Dark, ThemeVariant.Default, ThemeManager.ShareXLight, ThemeManager.ShareXDark];

    // The table the theme DLLs get: made once, never freed (it lives as long as the process).
    private static Table* table;

    // The handles: slot i is handle i + 1 (0 is null).
    private static object?[] slots = new object?[256];
    private static int count;

    // The theme's root dictionary (its own resources, StaticResource), and the name scope of the template being built.
    private static ResourceDictionary? root;
    private static INameScope? scope;

    // The theme's strings, by their address in the DLL's static data: each made once.
    private static readonly Dictionary<nint, string> Strings = new(512);

    // The theme's notification of the app's state (its ShareXThemeAccent export, when it has one), and the values it keeps
    // by number (Cell): what its derived colors follow.
    private static nint accentExport;
    private static readonly List<Cell?> Cells = new(64);

    // What holds functions of the DLL whose code runs now (the theme being made, or the one whose deferred entry or
    // template is being built): its dictionary, its templates, its deferred entries, weakly. Once none is left, nothing
    // can call into that DLL again, and it can be freed (ThemeFile.FreeUnused).
    private static Holders? holders;

    /// <summary>
    /// Builds the theme of a loaded DLL: calls its ShareXCreateTheme and gives the root dictionary it made. The theme's
    /// <paramref name="accent"/> export (0 for none) is what <see cref="AccentChanged"/> tells the app's accent color and
    /// variant to. <paramref name="theirs"/> gets, weakly, every object made then or later that holds one of the DLL's
    /// functions. A theme made after another replaces it: the accent goes to the new one, which keeps values of its own.
    /// </summary>
    public static ResourceDictionary Create(nint createTheme, nint accent, Holders theirs)
    {
        accentExport = accent;
        Cells.Clear();
        return Make(createTheme, theirs);
    }

    /// <summary>
    /// Builds the theme of another loaded DLL, for use beside the one in use (the editors' styles): its own root dictionary for its
    /// own resources, and none of the accent the look in use follows.
    /// </summary>
    public static ResourceDictionary CreateAdditional(nint createTheme, Holders theirs) => Make(createTheme, theirs);

    private static ResourceDictionary Make(nint createTheme, Holders theirs)
    {
        var mark = count;
        var outer = holders;
        var outerRoot = root;
        holders = theirs;
        try
        {
            var made = (ResourceDictionary)Target(((delegate* unmanaged[Stdcall]<Table*, nint>)createTheme)(TableOnce()))!;
            theirs.Root = made;
            theirs.Add(new WeakReference(made));
            return made;
        }
        finally
        {
            holders = outer;
            root = outerRoot;
            Release(mark);
        }
    }

    /// <summary>What holds the functions of one theme DLL, weakly, and the theme's root dictionary (its own resources).</summary>
    public sealed class Holders : List<WeakReference>
    {
        public Holders(int capacity)
            : base(capacity)
        {
        }

        public ResourceDictionary? Root { get; set; }
    }

    /// <summary>
    /// A theme DLL is about to be freed: its strings, cached by their address in its static data, are forgotten (another
    /// DLL may be mapped there later).
    /// </summary>
    public static void ForgetStrings() => Strings.Clear();

    /// <summary>
    /// Tells the theme the app's accent color (0xAARRGGBB: Windows' or the settings') and whether the dark variant is in
    /// use, when either changes: the theme computes what it derives from them and sets it through <see cref="CellSet"/>.
    /// </summary>
    public static void AccentChanged(uint accent, bool dark)
    {
        if (accentExport == 0 || table is null)
        {
            return;
        }

        var mark = count;
        try
        {
            ((delegate* unmanaged[Stdcall]<Table*, uint, int, void>)accentExport)(table, accent, dark ? 1 : 0);
        }
        finally
        {
            Release(mark);
        }
    }

    private static Table* TableOnce()
    {
        if (table is not null)
        {
            return table;
        }

        var made = (Table*)NativeMemory.Alloc((nuint)sizeof(Table));
        made->Str = &Str;
        made->Number = &Number;
        made->Enum = &Enum;
        made->Ctor = &Ctor;
        made->Static = &Static;
        made->Type = &TypeOf;
        made->Property = &Property;
        made->New = &New;
        made->EndInit = &EndInit;
        made->Set = &Set;
        made->Bind = &Bind;
        made->SetMember = &SetMember;
        made->Add = &Add;
        made->AddItem = &AddItem;
        made->AddTo = &AddTo;
        made->Name = &Name;
        made->NewArray = &NewArray;
        made->ArraySet = &ArraySet;
        made->Dictionary = &Dictionary;
        made->Entry = &Entry;
        made->Deferred = &Deferred;
        made->ThemeDictionary = &ThemeDictionary;
        made->Resource = &Resource;
        made->Selector = &Selector;
        made->Template = &Template;
        made->DynamicResource = &DynamicResource;
        made->PathStart = &PathStart;
        made->PathStep = &PathStep;
        made->PathEnd = &PathEnd;
        made->BindingAnchor = &BindingAnchor;
        made->CellBinding = &CellBinding;
        made->CellSet = &CellSet;
        made->BoxShadow = &BoxShadow;
        made->Geometry = &Geometry;
        made->Text = &Text;
        table = made;
        return made;
    }

    private static nint Handle(object? value)
    {
        if (value is null)
        {
            return 0;
        }

        if (count == slots.Length)
        {
            Array.Resize(ref slots, count * 2);
        }

        slots[count] = value;
        return ++count;
    }

    private static object? Target(nint handle) => handle == 0 ? null : slots[handle - 1];

    private static void Release(int mark)
    {
        Array.Clear(slots, mark, count - mark);
        count = mark;
    }

    // A function of the theme's (a deferred entry's, a template's): what it made, its handles released. What it makes
    // that holds its DLL's functions goes to that DLL's holders.
    private static object? Call(nint function, object? argument, Holders? theirs)
    {
        var mark = count;
        var outer = holders;
        var outerRoot = root;
        holders = theirs;
        root = theirs?.Root ?? root;
        try
        {
            return Target(((delegate* unmanaged[Stdcall]<Table*, nint, nint>)function)(table, Handle(argument)));
        }
        finally
        {
            holders = outer;
            root = outerRoot;
            Release(mark);
        }
    }

    // An object that holds one of the DLL's functions, for its holders.
    private static T Held<T>(T made)
        where T : class
    {
        holders?.Add(new WeakReference(made));
        return made;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint Str(char* text, int length)
    {
        if (!Strings.TryGetValue((nint)text, out var made))
        {
            made = new string(text, 0, length);
            Strings[(nint)text] = made;
        }

        return Handle(made);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint Number(int kind, double value) => Handle(kind switch
    {
        1 => (float)value,
        2 => (int)value,
        3 => value != 0,
        4 => (long)value,
        5 => (uint)value,
        6 => (byte)value,
        _ => (object)value,
    });

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint Enum(int id, int value) => Handle(ThemeSurface.Enum(id, value));

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint Ctor(int id, double a0, double a1, double a2, double a3, double a4, double a5) =>
        Handle(ThemeSurface.Ctor(id, a0, a1, a2, a3, a4, a5));

    // An object made from its name (a FontFamily from "Segoe UI Variable Text, Segoe UI"): Avalonia's own constructor.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint Text(int id, nint text) => Handle(ThemeSurface.Text(id, (string)Target(text)!));

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint Static(int id) => Handle(ThemeSurface.Static(id));

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint TypeOf(int id) => Handle(ThemeSurface.TypeOf(id));

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint Property(int id) => Handle(ThemeSurface.Property(id));

    // A new object, its initialization begun (as compiled XAML does; EndInit ends it once its members are set).
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint New(int id)
    {
        var made = ThemeSurface.New(id);
        (made as ISupportInitialize)?.BeginInit();
        return Handle(made);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void EndInit(nint target) => ((ISupportInitialize)Target(target)!).EndInit();

    // A property set at a priority, or as its current value (Unset: what a grid's parsed definitions do).
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void Set(nint target, int property, nint value, int priority)
    {
        var made = (AvaloniaObject)Target(target)!;
        if ((BindingPriority)priority == BindingPriority.Unset)
        {
            made.SetCurrentValue(ThemeSurface.Property(property), Target(value));
        }
        else
        {
            made.SetValue(ThemeSurface.Property(property), Target(value), (BindingPriority)priority);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void Bind(nint target, int property, nint binding) =>
        ((AvaloniaObject)Target(target)!).Bind(ThemeSurface.Property(property), (BindingBase)Target(binding)!);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void SetMember(nint target, int member, nint value) => ThemeSurface.SetMember(member, Target(target)!, Target(value));

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void Add(nint target, int collection, nint item) => ThemeSurface.Add(collection, Target(target)!, Target(item));

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void AddItem(nint target, int items, nint item) => ThemeSurface.AddItem(items, Target(target)!, Target(item));

    // An item added to the collection an Avalonia property holds already (a brush's gradient stops).
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void AddTo(nint target, int property, nint item) =>
        ((IList)((AvaloniaObject)Target(target)!).GetValue(ThemeSurface.Property(property))!).Add(Target(item));

    // A control's name, registered in the name scope of the template being built (its parts are found by name).
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void Name(nint target, nint name)
    {
        var element = (StyledElement)Target(target)!;
        var text = (string)Target(name)!;
        element.Name = text;
        scope?.Register(text, element);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint NewArray(int id, int length) => Handle(ThemeSurface.NewArray(id, length));

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void ArraySet(nint array, int id, int index, nint value) => ThemeSurface.ArraySet(id, (Array)Target(array)!, index, Target(value));

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint Dictionary(int capacity)
    {
        var dictionary = new ResourceDictionary();
        dictionary.EnsureCapacity(capacity);
        return Handle(dictionary);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void Entry(nint dictionary, nint key, nint value) => ((ResourceDictionary)Target(dictionary)!).Add(Target(key)!, Target(value));

    // A deferred entry: the theme's function makes it the first time it is looked up, as compiled XAML's are made.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void Deferred(nint dictionary, nint key, delegate* unmanaged[Stdcall]<Table*, nint, nint> factory)
    {
        var owner = (ResourceDictionary)Target(dictionary)!;
        owner.AddDeferred(Target(key)!, Held(new DeferredEntry((nint)factory, owner, holders)));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint ThemeDictionary(nint dictionary, int variant)
    {
        var theme = new ResourceDictionary();
        ((ResourceDictionary)Target(dictionary)!).ThemeDictionaries[Variants[variant]] = theme;
        return Handle(theme);
    }

    // One of the theme's own resources (a StaticResource of its XAML): its entry, made once.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint Resource(nint key) => Handle(root!.TryGetResource(Target(key)!, null, out var value) ? value : null);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint Selector(nint previous, int op, nint a, nint b)
    {
        var before = (Selector?)Target(previous);
        return Handle(op switch
        {
            0 => Selectors.Nesting(null),
            1 => before!.Template(),
            2 => before!.Child(),
            3 => before.Descendant(),
            4 => before.OfType((Type)Target(a)!),
            5 => before.Is((Type)Target(a)!),
            6 => before.Class((string)Target(a)!),
            7 => before.Name((string)Target(a)!),
            8 => before.Not((Selector)Target(a)!),
            9 => Selectors.Or(before!, (Selector)Target(a)!),
            10 => before.PropertyEquals((AvaloniaProperty)Target(a)!, Target(b)),
            11 => before.NthChild((int)a, (int)b),
            12 => before.NthLastChild((int)a, (int)b),
            _ => throw new ArgumentOutOfRangeException(nameof(op)),
        });
    }

    // A template: its function builds the tree each time it is applied, in a new name scope (a child of the one being
    // built, for a template inside a template), as compiled XAML's deferred content does.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint Template(int kind, delegate* unmanaged[Stdcall]<Table*, nint, nint> build, int childScope)
    {
        var function = (nint)build;
        var parent = childScope != 0 ? scope : null;
        var theirs = holders;
        return Handle(Held<object>(kind switch
        {
            0 => new ControlTemplate { Content = Builder<Control>(function, parent, theirs) },
            1 => new DataTemplate { Content = Builder<Control>(function, parent, theirs) },
            2 => new ItemsPanelTemplate { Content = Builder<Control>(function, parent, theirs) },
            3 => new FocusAdornerTemplate { Content = Builder<Control>(function, parent, theirs) },
            4 => new MarkupTemplate { Content = Builder<Control>(function, parent, theirs) },
            5 => new WindowDrawnDecorationsTemplate { Content = Builder<WindowDrawnDecorationsContent>(function, parent, theirs) },
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        }));
    }

    private static Func<IServiceProvider, object> Builder<T>(nint function, INameScope? parent, Holders? theirs)
        where T : class => _ =>
    {
        var names = parent is null ? new NameScope() : (INameScope)NewChildNameScope(parent);
        var outer = scope;
        scope = names;
        try
        {
            var made = (T)Call(function, null, theirs)!;
            names.Complete();
            return new TemplateResult<T>(made, names);
        }
        finally
        {
            scope = outer;
        }
    };

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint DynamicResource(nint key, int priority, nint anchor, int variant)
    {
        var resource = new DynamicResourceExtension(Target(key)!);
        DynamicPriority(resource) = (BindingPriority)priority;
        DynamicAnchor(resource) = Target(anchor);
        DynamicVariant(resource) = variant >= 0 ? Variants[variant] : null;
        return Handle(resource);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint PathStart() => Handle(new CompiledBindingPathBuilder());

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void PathStep(nint builder, int op, nint a, int b)
    {
        var path = (CompiledBindingPathBuilder)Target(builder)!;
        _ = op switch
        {
            0 => path.Not(),
            1 => path.Self(),
            2 => path.TemplatedParent(),
            3 => path.Ancestor((Type)Target(a)!, b),
            4 => path.VisualAncestor((Type)Target(a)!, b),
            5 => path.ElementName(scope!, (string)Target(a)!),
            6 => path.Property((AvaloniaProperty)Target(a)!, PropertyInfoAccessorFactory.CreateAvaloniaPropertyAccessor, b != 0),
            7 => path.Property(ThemeSurface.BindingProperty(b), PropertyInfoAccessorFactory.CreateInpcPropertyAccessor, a != 0),
            8 => path.Command((string)Target(a)!, ThemeSurface.BindingCommand(b), null, null),
            9 => path.TypeCast((Type)Target(a)!),
            _ => throw new ArgumentOutOfRangeException(nameof(op)),
        };
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint PathEnd(nint builder) => Handle(((CompiledBindingPathBuilder)Target(builder)!).Build());

    // A binding's default anchor (the element its XAML was written in, for a target that is not a control).
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void BindingAnchor(nint binding, nint anchor) => SetDefaultAnchor((CompiledBinding)Target(binding)!, new WeakReference(Target(anchor)));

    // A value the theme keeps by number (kind 0 a color, 1 box shadows) and sets when it changes, as a binding source: a
    // binding made from it holds the last value set, then follows. How a theme follows the app's accent, with the
    // arithmetic of its own (AccentChanged): ShareX only holds the values.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint CellBinding(int index, int kind) => Handle(CellOf(index, kind).ToBinding());

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void CellSet(int index, int kind, nint value) => CellOf(index, kind).Set(Target(value)!);

    private static Cell CellOf(int index, int kind)
    {
        while (Cells.Count <= index)
        {
            Cells.Add(null);
        }

        return Cells[index] ??= kind == 0 ? new Cell<Color>() : new Cell<BoxShadows>();
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint BoxShadow(double x, double y, double blur, double spread, uint color, int inset) =>
        // inset 2: no shadow at all (the XAML value none).
        Handle(inset == 2 ? default(BoxShadows) : new BoxShadows(new BoxShadow { OffsetX = x, OffsetY = y, Blur = blur, Spread = spread, Color = Color.FromUInt32(color), IsInset = inset != 0 }));

    // A geometry from the commands the theme compiler recorded (ShareX.ThemeCompiler/Recording.cs: the format), read in
    // place from the DLL's static data.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint Geometry(byte* data, int length)
    {
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.SetFillRule(data[0] == 1 ? FillRule.EvenOdd : FillRule.NonZero);
            var at = data + 1;
            for (char op; (op = (char)*at++) != '.';)
            {
                switch (op)
                {
                    case 'M':
                    case 'm':
                        context.BeginFigure(Point(ref at), op == 'M');
                        break;
                    case 'L':
                        context.LineTo(Point(ref at));
                        break;
                    case 'C':
                        context.CubicBezierTo(Point(ref at), Point(ref at), Point(ref at));
                        break;
                    case 'Q':
                        context.QuadraticBezierTo(Point(ref at), Point(ref at));
                        break;
                    case 'A':
                    {
                        var to = Point(ref at);
                        var size = new Size(Read(ref at), Read(ref at));
                        var rotation = Read(ref at);
                        var flags = *at++;
                        context.ArcTo(to, size, rotation, (flags & 1) != 0, (flags & 2) != 0 ? SweepDirection.Clockwise : SweepDirection.CounterClockwise);
                        break;
                    }

                    case 'Z':
                    case 'O':
                        context.EndFigure(op == 'Z');
                        break;
                    default:
                        throw new FormatException("Theme geometry: unknown command.");
                }
            }
        }

        return Handle(geometry);

        static Point Point(ref byte* at) => new(Read(ref at), Read(ref at));

        static double Read(ref byte* at)
        {
            var value = Unsafe.ReadUnaligned<double>(at);
            at += 8;
            return value;
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_priority")]
    private static extern ref BindingPriority DynamicPriority(DynamicResourceExtension resource);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_anchor")]
    private static extern ref object? DynamicAnchor(DynamicResourceExtension resource);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_themeVariant")]
    private static extern ref ThemeVariant? DynamicVariant(DynamicResourceExtension resource);

    // A name scope inside the template being built (a template within a template: its names first, then the outer's).
    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    [return: UnsafeAccessorType("Avalonia.Controls.ChildNameScope, Avalonia.Base")]
    private static extern object NewChildNameScope(INameScope parent);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_DefaultAnchor")]
    private static extern void SetDefaultAnchor(CompiledBinding binding, WeakReference? anchor);

    // A deferred entry of the theme's: its function, called with the dictionary that holds it.
    private sealed class DeferredEntry(nint function, ResourceDictionary owner, Holders? theirs) : IDeferredContent
    {
        public object? Build(IServiceProvider? serviceProvider) => Call(function, owner, theirs);
    }

    // A value kept by number: a binding source that replays its last value to whoever subscribes, and tells them each
    // change (a value equal to the last is not told).
    private abstract class Cell
    {
        public abstract void Set(object value);

        public abstract BindingBase ToBinding();
    }

    private sealed class Cell<T> : Cell, IObservable<T>
        where T : struct
    {
        private readonly List<IObserver<T>> observers = new(4);
        private T? last;

        public override void Set(object value)
        {
            var next = (T)value;
            if (this.last is { } before && EqualityComparer<T>.Default.Equals(before, next))
            {
                return;
            }

            this.last = next;
            foreach (var observer in this.observers.ToArray())
            {
                observer.OnNext(next);
            }
        }

        public override BindingBase ToBinding() => ((IObservable<T>)this).ToBinding();

        public IDisposable Subscribe(IObserver<T> observer)
        {
            this.observers.Add(observer);
            if (this.last is { } value)
            {
                observer.OnNext(value);
            }

            return new Removal(this.observers, observer);
        }

        private sealed class Removal(List<IObserver<T>> observers, IObserver<T> observer) : IDisposable
        {
            public void Dispose() => observers.Remove(observer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Table
    {
        public delegate* unmanaged[Stdcall]<char*, int, nint> Str;
        public delegate* unmanaged[Stdcall]<int, double, nint> Number;
        public delegate* unmanaged[Stdcall]<int, int, nint> Enum;
        public delegate* unmanaged[Stdcall]<int, double, double, double, double, double, double, nint> Ctor;
        public delegate* unmanaged[Stdcall]<int, nint> Static;
        public delegate* unmanaged[Stdcall]<int, nint> Type;
        public delegate* unmanaged[Stdcall]<int, nint> Property;
        public delegate* unmanaged[Stdcall]<int, nint> New;
        public delegate* unmanaged[Stdcall]<nint, void> EndInit;
        public delegate* unmanaged[Stdcall]<nint, int, nint, int, void> Set;
        public delegate* unmanaged[Stdcall]<nint, int, nint, void> Bind;
        public delegate* unmanaged[Stdcall]<nint, int, nint, void> SetMember;
        public delegate* unmanaged[Stdcall]<nint, int, nint, void> Add;
        public delegate* unmanaged[Stdcall]<nint, int, nint, void> AddItem;
        public delegate* unmanaged[Stdcall]<nint, int, nint, void> AddTo;
        public delegate* unmanaged[Stdcall]<nint, nint, void> Name;
        public delegate* unmanaged[Stdcall]<int, int, nint> NewArray;
        public delegate* unmanaged[Stdcall]<nint, int, int, nint, void> ArraySet;
        public delegate* unmanaged[Stdcall]<int, nint> Dictionary;
        public delegate* unmanaged[Stdcall]<nint, nint, nint, void> Entry;
        public delegate* unmanaged[Stdcall]<nint, nint, delegate* unmanaged[Stdcall]<Table*, nint, nint>, void> Deferred;
        public delegate* unmanaged[Stdcall]<nint, int, nint> ThemeDictionary;
        public delegate* unmanaged[Stdcall]<nint, nint> Resource;
        public delegate* unmanaged[Stdcall]<nint, int, nint, nint, nint> Selector;
        public delegate* unmanaged[Stdcall]<int, delegate* unmanaged[Stdcall]<Table*, nint, nint>, int, nint> Template;
        public delegate* unmanaged[Stdcall]<nint, int, nint, int, nint> DynamicResource;
        public delegate* unmanaged[Stdcall]<nint> PathStart;
        public delegate* unmanaged[Stdcall]<nint, int, nint, int, void> PathStep;
        public delegate* unmanaged[Stdcall]<nint, nint> PathEnd;
        public delegate* unmanaged[Stdcall]<nint, nint, void> BindingAnchor;
        public delegate* unmanaged[Stdcall]<int, int, nint> CellBinding;
        public delegate* unmanaged[Stdcall]<int, int, nint, void> CellSet;
        public delegate* unmanaged[Stdcall]<double, double, double, double, uint, int, nint> BoxShadow;
        public delegate* unmanaged[Stdcall]<byte*, int, nint> Geometry;
        public delegate* unmanaged[Stdcall]<int, nint, nint> Text;
    }
}
