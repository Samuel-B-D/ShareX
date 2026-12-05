namespace ShareX.ThemeCompiler;

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;

using Avalonia;
using Avalonia.Data;

using Mono.Cecil;
using Mono.Cecil.Cil;

/// <summary>The assemblies the compiler runs, prepared with Mono.Cecil (copies in its work folder).</summary>
internal static class Assemblies
{
    /// <summary>A copy of an x86 IL assembly marked for any processor (its IL is the same), loadable here.</summary>
    public static string AnyCpu(string path, string work)
    {
        var target = Path.Combine(work, Path.GetFileName(path));
        using (var module = ModuleDefinition.ReadModule(path, new ReaderParameters { InMemory = true }))
        {
            module.Architecture = TargetArchitecture.I386;
            module.Attributes &= ~(ModuleAttributes.Required32Bit | ModuleAttributes.Preferred32Bit);
            module.Write(target);
        }

        return target;
    }

    /// <summary>
    /// A copy of the theme's assembly where every call to <c>AvaloniaObject.Bind(property, binding)</c> (the compiled
    /// XAML's only way to bind) goes through <see cref="Recorder.Bind"/>, which keeps the binding object the XAML made:
    /// what the theme DLL makes again.
    /// </summary>
    public static string RecordBindings(string path, string work, string deps, string ShareX)
    {
        var target = Path.Combine(work, Path.GetFileName(path));
        var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(AppContext.BaseDirectory);
        resolver.AddSearchDirectory(Path.GetDirectoryName(ShareX)!);
        resolver.AddSearchDirectory(deps);
        using var module = ModuleDefinition.ReadModule(path, new ReaderParameters { InMemory = true, AssemblyResolver = resolver });
        var record = module.ImportReference(typeof(Recorder).GetMethod(nameof(Recorder.Bind)));
        var count = 0;
        foreach (var type in module.GetTypes())
        {
            foreach (var method in type.Methods)
            {
                if (!method.HasBody)
                {
                    continue;
                }

                foreach (var instruction in method.Body.Instructions)
                {
                    if ((instruction.OpCode == OpCodes.Call || instruction.OpCode == OpCodes.Callvirt)
                        && instruction.Operand is MethodReference { Name: "Bind", DeclaringType.FullName: "Avalonia.AvaloniaObject" } called
                        && called.Parameters.Count == 2 && called.Parameters[1].ParameterType.FullName == "Avalonia.Data.BindingBase")
                    {
                        instruction.OpCode = OpCodes.Call;
                        instruction.Operand = record;
                        ++count;
                    }
                }
            }
        }

        // The theme assembly builds for x86 like the rest of ShareX: mark the copy for any processor to load it here.
        module.Architecture = TargetArchitecture.I386;
        module.Attributes &= ~(ModuleAttributes.Required32Bit | ModuleAttributes.Preferred32Bit);
        module.Write(target);
        Console.Out.WriteLine($"theme compiler: {count} binding calls recorded in {Path.GetFileName(path)}");
        return target;
    }
}

/// <summary>The bindings the theme's XAML made, by target object, in the order made.</summary>
public static class Recorder
{
    private static readonly ConditionalWeakTable<AvaloniaObject, List<(AvaloniaProperty Property, BindingBase Binding)>> Bindings = new();

    public static BindingExpressionBase Bind(AvaloniaObject target, AvaloniaProperty property, BindingBase binding)
    {
        Bindings.GetOrCreateValue(target).Add((property, binding));
        return target.Bind(property, binding);
    }

    public static List<(AvaloniaProperty Property, BindingBase Binding)>? Of(AvaloniaObject target) =>
        Bindings.TryGetValue(target, out var list) ? list : null;
}
