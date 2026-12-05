namespace ShareX.ThemeCompiler;

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;

/// <summary>
/// <c>ShareX.ThemeCompiler --theme theme.dll --sharex ShareX.Avalonia.dll --deps folder --root Type --out Theme.g.cs</c>:
/// compiles a theme (its AXAML compiled by Avalonia into theme.dll) into the C# of its theme DLL. Exit code 1 with errors on
/// the console (the surface lacking what the theme needs, something the compiler cannot express), 0 when written.
/// </summary>
internal static class Program
{
    public static int Main(string[] args)
    {
        string? theme = null, sharex = null, deps = null, root = null, output = null;
        for (var i = 0; i + 1 < args.Length; i += 2)
        {
            switch (args[i])
            {
                case "--theme": theme = args[i + 1]; break;
                case "--sharex": sharex = args[i + 1]; break;
                case "--deps": deps = args[i + 1]; break;
                case "--root": root = args[i + 1]; break;
                case "--out": output = args[i + 1]; break;
            }
        }

        if (theme is null || sharex is null || deps is null || root is null || output is null)
        {
            Console.Error.WriteLine("usage: ShareX.ThemeCompiler --theme theme.dll --sharex ShareX.Avalonia.dll --deps folder --root Type --out file.cs");
            return 2;
        }

        var work = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!, "themecompiler");
        Directory.CreateDirectory(work);

        // ShareX's IL assemblies are built for the platform of the ShareX.exe the theme goes with (x64, ARM64 or x86): a copy
        // of each marked for any processor loads in this process, whichever that is. The theme's assembly is rewritten so
        // that every binding it makes is recorded (Recorder.Bind).
        var copies = new Dictionary<string, string>(StringComparer.Ordinal);
        string Copy(string path)
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (!copies.TryGetValue(name, out var copy))
            {
                copies[name] = copy = Assemblies.AnyCpu(path, work);
            }

            return copy;
        }

        var sharexCopy = Copy(sharex);
        var themeCopy = Assemblies.RecordBindings(theme, work, deps, sharexCopy);
        var themeName = AssemblyName.GetAssemblyName(themeCopy).Name;
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            if (name.Name == themeName)
            {
                return context.LoadFromAssemblyPath(themeCopy);
            }

            var candidate = Path.Combine(deps, name.Name + ".dll");
            if (!File.Exists(candidate))
            {
                return null;
            }

            // ShareX's own assemblies (the IL of ShareX.Avalonia, ShareX.Icons...) as copies for any processor.
            return context.LoadFromAssemblyPath(name.Name!.StartsWith("ShareX", StringComparison.Ordinal) ? Copy(candidate) : candidate);
        };

        AppBuilder.Configure<Application>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = true })
            .SetupWithoutStarting();
        Recording.Start();

        var sharexAssembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(sharexCopy);
        var themeAssembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(themeCopy);
        var surface = Surface.Load(sharexAssembly);
        var rootType = themeAssembly.GetType(root) ?? throw new InvalidOperationException($"No type {root} in {theme}.");
        var dictionary = (ResourceDictionary)Activator.CreateInstance(rootType)!;
        Application.Current!.Resources.MergedDictionaries.Add(dictionary);

        var emitter = new Emitter(surface, themeAssembly);
        string code;
        try
        {
            code = emitter.Theme(dictionary);
        }
        catch (ThemeException exception)
        {
            Console.Error.WriteLine($"error SXTHEME02: {exception.Message}");
            return 1;
        }

        if (surface.Missing.Count > 0)
        {
            // What it would be, for looking at where each missing entry is used (0 for it).
            File.WriteAllText(output + ".incomplete", code);
            Console.Error.WriteLine($"error SXTHEME01: ShareX's theme surface does not have {surface.Missing.Count} entries the theme needs. It is the public surface of Avalonia (Base, Controls, Markup, Markup.Xaml, ColorPicker) and of the ShareX.Avalonia controls ShareX's views use, with the closed generic types those mention; a theme cannot use a type, member, constructor or generic instantiation outside it:");
            foreach (var line in surface.Missing)
            {
                Console.Error.WriteLine(line);
            }

            return 1;
        }

        File.WriteAllText(output, code);
        Console.Out.WriteLine($"theme compiled: {emitter.Summary}");
        return 0;
    }
}

/// <summary>What the theme does that the compiler cannot express: the build fails with it.</summary>
internal sealed class ThemeException(string message) : Exception(message);
