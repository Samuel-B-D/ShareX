#region License Information (GPL v3)

/*
    ShareX - A program that allows you to take screenshots and share any file type
    Copyright (c) 2007-2026 ShareX Team

    This program is free software; you can redistribute it and/or
    modify it under the terms of the GNU General Public License
    as published by the Free Software Foundation; either version 2
    of the License, or (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU General Public License for more details.

    You should have received a copy of the GNU General Public License
    along with this program; if not, write to the Free Software
    Foundation, Inc., 51 Franklin Street, Fifth Floor, Boston, MA  02110-1301, USA.

    Optionally you can also view the license at <http://www.gnu.org/licenses/>.
*/

#endregion License Information (GPL v3)

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace ShareX.Roslyn
{
    /// <summary>
    /// Generates ShareX.Generated.ShareXGeneratedMetadata_{Assembly}.Register(): reflection free metadata
    /// (ShareX.Metadata.TypeMetadata) for the classes marked, directly or through a base class, with
    /// [ShareX.Metadata.GenerateMetadata], and the [Description] and [Category] attributes of enum members.
    /// <para>
    /// Settings pages and image effect editors are built from the public properties of settings classes with their
    /// attributes, which TypeDescriptor and PropertyInfo only provide while the trimmer keeps every member of every type.
    /// Generated getters, setters, attribute instances and factories let the trimmer and NativeAOT drop everything that
    /// is not referenced.
    /// </para>
    /// </summary>
    [Generator(LanguageNames.CSharp)]
    public sealed class MetadataGenerator : IIncrementalGenerator
    {
        private const string AttributeName = "ShareX.Metadata.GenerateMetadataAttribute";
        private const string RegistryName = "ShareX.Metadata.TypeMetadataRegistry";
        private const string FactoryTypeName = "ShareX.HelpersLib.Json.LenientEnumConverterFactory";
        private const string GeneratedNamespace = "ShareX.Generated";

        private static readonly string[] IgnoredAttributeNamespaces =
        {
            "System.Runtime", "System.Diagnostics", "System.Text.Json", "Newtonsoft", "Microsoft.CodeAnalysis", "CommunityToolkit"
        };

        public static string GetMetadataClassName(string assemblyName)
        {
            return "ShareXGeneratedMetadata_" + new string(assemblyName.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());
        }

        /// <summary>Same condition as RegistrationGenerator, which calls the generated Register().</summary>
        public static bool IsEnabled(Compilation compilation)
        {
            return compilation.GetTypeByMetadataName(FactoryTypeName) != null && compilation.GetTypeByMetadataName(RegistryName) != null &&
                compilation.GetTypeByMetadataName(AttributeName) != null;
        }

        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            context.RegisterSourceOutput(context.CompilationProvider, static (spc, compilation) =>
            {
                if (!IsEnabled(compilation))
                {
                    return;
                }

                spc.AddSource("ShareXGeneratedMetadata.g.cs", new Emitter(compilation, spc.CancellationToken).Generate());
            });
        }

        private sealed class Emitter
        {
            private readonly Compilation _compilation;
            private readonly System.Threading.CancellationToken _cancellationToken;
            private readonly INamedTypeSymbol _attribute;
            private readonly INamedTypeSymbol? _description;
            private readonly INamedTypeSymbol? _category;
            private readonly INamedTypeSymbol? _attributeUsage;

            public Emitter(Compilation compilation, System.Threading.CancellationToken cancellationToken)
            {
                _compilation = compilation;
                _cancellationToken = cancellationToken;
                _attribute = compilation.GetTypeByMetadataName(AttributeName)!;
                _description = compilation.GetTypeByMetadataName("System.ComponentModel.DescriptionAttribute");
                _category = compilation.GetTypeByMetadataName("System.ComponentModel.CategoryAttribute");
                _attributeUsage = compilation.GetTypeByMetadataName("System.AttributeUsageAttribute");
            }

            public string Generate()
            {
                List<INamedTypeSymbol> types = CollectTypes();
                List<INamedTypeSymbol> enums = CollectEnums();

                StringBuilder sb = new StringBuilder();
                sb.AppendLine("// <auto-generated/>");
                sb.AppendLine("#nullable disable");
                sb.AppendLine("#pragma warning disable CS0618, CS0612, CS0436, CA2255, IDE0079");
                sb.AppendLine();
                sb.AppendLine("namespace " + GeneratedNamespace);
                sb.AppendLine("{");
                sb.AppendLine("    /// <summary>Registers the reflection free type metadata of " + _compilation.AssemblyName + " with ShareX.Metadata.TypeMetadataRegistry.</summary>");
                sb.AppendLine("    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
                sb.AppendLine("    public static class " + GetMetadataClassName(_compilation.AssemblyName ?? "Assembly"));
                sb.AppendLine("    {");
                sb.AppendLine("        private static int registered;");
                sb.AppendLine();
                sb.AppendLine("        public static void Register()");
                sb.AppendLine("        {");
                sb.AppendLine("            if (global::System.Threading.Interlocked.Exchange(ref registered, 1) != 0)");
                sb.AppendLine("            {");
                sb.AppendLine("                return;");
                sb.AppendLine("            }");
                sb.AppendLine();

                if (types.Count > 0)
                {
                    sb.AppendLine("            global::ShareX.Metadata.TypeMetadataRegistry.AddResolver(Resolve);");
                }

                if (enums.Count > 0)
                {
                    sb.AppendLine("            global::ShareX.Metadata.TypeMetadataRegistry.AddEnumResolver(ResolveEnum);");
                }

                INamedTypeSymbol? flagsAttribute = _compilation.GetTypeByMetadataName("System.FlagsAttribute");
                List<INamedTypeSymbol> flagsEnums = flagsAttribute == null ? new List<INamedTypeSymbol>() : GetTypes(_compilation.Assembly.GlobalNamespace)
                    .Where(x => x.TypeKind == TypeKind.Enum && IsAccessible(x) && x.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, flagsAttribute)))
                    .OrderBy(x => Fq(x), System.StringComparer.Ordinal)
                    .ToList();

                if (flagsEnums.Count > 0)
                {
                    sb.AppendLine("            global::ShareX.Metadata.TypeMetadataRegistry.AddFlagsEnums(" + string.Join(", ", flagsEnums.Select(x => $"typeof({Fq(x)})")) + ");");
                }

                sb.AppendLine("        }");

                if (types.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("        private static global::ShareX.Metadata.TypeMetadata Resolve(global::System.Type type)");
                    sb.AppendLine("        {");

                    for (int i = 0; i < types.Count; i++)
                    {
                        sb.AppendLine($"            if (type == typeof({Fq(types[i])})) return Create{i}();");
                    }

                    sb.AppendLine("            return null;");
                    sb.AppendLine("        }");

                    for (int i = 0; i < types.Count; i++)
                    {
                        _cancellationToken.ThrowIfCancellationRequested();
                        AppendType(sb, types[i], i);
                    }
                }

                if (enums.Count > 0)
                {
                    AppendEnums(sb, enums);
                }

                sb.AppendLine("    }");
                sb.AppendLine("}");
                return sb.ToString();
            }

            private static string Fq(ITypeSymbol type) => type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

            // Types

            private List<INamedTypeSymbol> CollectTypes()
            {
                Dictionary<INamedTypeSymbol, bool> found = new Dictionary<INamedTypeSymbol, bool>(SymbolEqualityComparer.Default);
                Queue<INamedTypeSymbol> pending = new Queue<INamedTypeSymbol>();

                foreach (INamedTypeSymbol type in GetTypes(_compilation.Assembly.GlobalNamespace))
                {
                    if (type.TypeKind != TypeKind.Class || type.IsStatic || type.IsGenericType || !IsAccessible(type))
                    {
                        continue;
                    }

                    if (TryGetMetadataAttribute(type, out bool includeMemberTypes))
                    {
                        found[type] = includeMemberTypes;

                        if (includeMemberTypes)
                        {
                            pending.Enqueue(type);
                        }
                    }
                }

                // Classes used by the members of types that ask for them, in ShareX assemblies only.
                while (pending.Count > 0)
                {
                    INamedTypeSymbol owner = pending.Dequeue();

                    foreach (ITypeSymbol memberType in GetMembers(owner).Select(x => x.Type))
                    {
                        foreach (INamedTypeSymbol candidate in GetClassCandidates(memberType, 0))
                        {
                            if (!found.ContainsKey(candidate))
                            {
                                found[candidate] = true;
                                pending.Enqueue(candidate);
                            }
                        }
                    }
                }

                return found.Keys.OrderBy(x => Fq(x), System.StringComparer.Ordinal).ToList();
            }

            private IEnumerable<INamedTypeSymbol> GetClassCandidates(ITypeSymbol type, int depth)
            {
                if (depth > 3)
                {
                    yield break;
                }

                switch (type)
                {
                    case IArrayTypeSymbol array:
                        foreach (INamedTypeSymbol item in GetClassCandidates(array.ElementType, depth + 1)) yield return item;
                        break;
                    case INamedTypeSymbol { IsGenericType: true } generic:
                        foreach (ITypeSymbol argument in generic.TypeArguments)
                        {
                            foreach (INamedTypeSymbol item in GetClassCandidates(argument, depth + 1)) yield return item;
                        }
                        break;
                    case INamedTypeSymbol { TypeKind: TypeKind.Class, IsAbstract: false, IsStatic: false } named when IsShareXAssembly(named.ContainingAssembly) && IsAccessible(named):
                        yield return named;
                        break;
                }
            }

            private static bool IsShareXAssembly(IAssemblySymbol? assembly)
            {
                return assembly != null && (assembly.Name == "ShareX" || assembly.Name.StartsWith("ShareX.", System.StringComparison.Ordinal));
            }

            private bool TryGetMetadataAttribute(INamedTypeSymbol type, out bool includeMemberTypes)
            {
                includeMemberTypes = false;
                bool found = false;

                for (INamedTypeSymbol? current = type; current != null; current = current.BaseType)
                {
                    foreach (AttributeData data in current.GetAttributes())
                    {
                        if (SymbolEqualityComparer.Default.Equals(data.AttributeClass, _attribute))
                        {
                            found = true;

                            if (data.NamedArguments.Any(x => x.Key == "IncludeMemberTypes" && x.Value.Value is true))
                            {
                                includeMemberTypes = true;
                            }
                        }
                    }
                }

                return found;
            }

            private bool IsAccessible(INamedTypeSymbol symbol)
            {
                for (INamedTypeSymbol? current = symbol; current != null; current = current.ContainingType)
                {
                    if (current.IsGenericType)
                    {
                        return false;
                    }

                    switch (current.DeclaredAccessibility)
                    {
                        case Accessibility.Public:
                            break;
                        case Accessibility.Internal:
                        case Accessibility.ProtectedOrInternal:
                            if (!SymbolEqualityComparer.Default.Equals(current.ContainingAssembly, _compilation.Assembly)) return false;
                            break;
                        default:
                            return false;
                    }
                }

                return true;
            }

            private static IEnumerable<INamedTypeSymbol> GetTypes(INamespaceSymbol ns)
            {
                foreach (INamespaceOrTypeSymbol member in ns.GetMembers())
                {
                    if (member is INamespaceSymbol childNamespace)
                    {
                        foreach (INamedTypeSymbol type in GetTypes(childNamespace)) yield return type;
                    }
                    else if (member is INamedTypeSymbol type)
                    {
                        foreach (INamedTypeSymbol nested in GetTypeAndNested(type)) yield return nested;
                    }
                }
            }

            private static IEnumerable<INamedTypeSymbol> GetTypeAndNested(INamedTypeSymbol type)
            {
                yield return type;

                foreach (INamedTypeSymbol nested in type.GetTypeMembers())
                {
                    foreach (INamedTypeSymbol inner in GetTypeAndNested(nested)) yield return inner;
                }
            }

            // Members

            private sealed class Member
            {
                public string Name = "";
                public ITypeSymbol Type = null!;
                public bool IsField;
                public bool CanSet;
                public ISymbol Symbol = null!;
            }

            private IEnumerable<Member> GetMembers(INamedTypeSymbol type)
            {
                List<Member> members = new List<Member>();
                HashSet<string> seen = new HashSet<string>();

                // Most derived first so overridden and hidden members are skipped.
                List<List<Member>> levels = new List<List<Member>>();

                for (INamedTypeSymbol? current = type; current != null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
                {
                    List<Member> level = new List<Member>();

                    foreach (ISymbol symbol in current.GetMembers())
                    {
                        if (symbol.IsStatic || symbol.DeclaredAccessibility != Accessibility.Public || symbol.IsImplicitlyDeclared)
                        {
                            continue;
                        }

                        if (symbol is IPropertySymbol property)
                        {
                            if (property.IsIndexer || property.GetMethod == null || property.GetMethod.DeclaredAccessibility != Accessibility.Public ||
                                !IsSupportedType(property.Type) || !seen.Add(property.Name))
                            {
                                continue;
                            }

                            IMethodSymbol? setter = property.SetMethod;
                            bool canSet = setter != null && !setter.IsInitOnly && IsSetterAccessible(setter);

                            level.Add(new Member { Name = property.Name, Type = property.Type, CanSet = canSet, Symbol = property });
                        }
                        else if (symbol is IFieldSymbol field)
                        {
                            if (field.IsConst || !IsSupportedType(field.Type) || !seen.Add(field.Name))
                            {
                                continue;
                            }

                            level.Add(new Member { Name = field.Name, Type = field.Type, IsField = true, CanSet = !field.IsReadOnly, Symbol = field });
                        }
                    }

                    levels.Add(level);
                }

                // Same order as reflection: members of the most derived class first.
                foreach (List<Member> level in levels)
                {
                    members.AddRange(level);
                }

                return members;
            }

            private bool IsSetterAccessible(IMethodSymbol setter)
            {
                switch (setter.DeclaredAccessibility)
                {
                    case Accessibility.Public:
                        return true;
                    case Accessibility.Internal:
                    case Accessibility.ProtectedOrInternal:
                        return SymbolEqualityComparer.Default.Equals(setter.ContainingAssembly, _compilation.Assembly);
                    default:
                        return false;
                }
            }

            private static bool IsSupportedType(ITypeSymbol type)
            {
                return type.TypeKind != TypeKind.Pointer && type.TypeKind != TypeKind.FunctionPointer && type.TypeKind != TypeKind.Dynamic && !type.IsRefLikeType;
            }

            private void AppendType(StringBuilder sb, INamedTypeSymbol type, int index)
            {
                string typeName = Fq(type);
                List<Member> members = GetMembers(type).ToList();

                bool instantiable = !type.IsAbstract && type.InstanceConstructors.Any(x => x.Parameters.Length == 0 && IsSetterAccessibleSymbol(x));
                IMethodSymbol? clone = FindClone(type);

                sb.AppendLine();
                sb.AppendLine($"        private static global::ShareX.Metadata.TypeMetadata Create{index}()");
                sb.AppendLine("        {");
                sb.AppendLine("            return new global::ShareX.Metadata.TypeMetadata(");
                sb.AppendLine($"                typeof({typeName}),");
                sb.AppendLine(instantiable ? $"                static () => new {typeName}()," : "                null,");
                sb.AppendLine(clone != null ? $"                static o => (({typeName})o).Clone()," : "                null,");
                sb.AppendLine("                static () => new global::ShareX.Metadata.MemberMetadata[]");
                sb.AppendLine("                {");

                foreach (Member member in members)
                {
                    string memberType = Fq(member.Type);
                    string getter = $"static o => (({typeName})o).{member.Name}";
                    string setter = member.CanSet ? $"static (o, v) => (({typeName})o).{member.Name} = ({memberType})v" : "null";
                    string attributes = FormatAttributes(GetMemberAttributes(member.Symbol));

                    sb.AppendLine($"                    new global::ShareX.Metadata.MemberMetadata(\"{member.Name}\", typeof({memberType}), {(member.IsField ? "true" : "false")}, {getter}, {setter}, {attributes}),");
                }

                sb.AppendLine("                },");
                sb.AppendLine($"                {FormatAttributes(GetTypeAttributes(type))});");
                sb.AppendLine("        }");
            }

            private bool IsSetterAccessibleSymbol(IMethodSymbol constructor)
            {
                switch (constructor.DeclaredAccessibility)
                {
                    case Accessibility.Public:
                        return true;
                    case Accessibility.Internal:
                    case Accessibility.ProtectedOrInternal:
                        return SymbolEqualityComparer.Default.Equals(constructor.ContainingAssembly, _compilation.Assembly);
                    default:
                        return false;
                }
            }

            private static IMethodSymbol? FindClone(INamedTypeSymbol type)
            {
                for (INamedTypeSymbol? current = type; current != null; current = current.BaseType)
                {
                    foreach (ISymbol symbol in current.GetMembers("Clone"))
                    {
                        if (symbol is IMethodSymbol { IsStatic: false, Parameters.Length: 0, TypeParameters.Length: 0, MethodKind: MethodKind.Ordinary } method &&
                            method.DeclaredAccessibility == Accessibility.Public && method.ReturnType.IsReferenceType)
                        {
                            return method;
                        }
                    }
                }

                return null;
            }

            // Attributes

            private IEnumerable<AttributeData> GetMemberAttributes(ISymbol symbol)
            {
                if (symbol is IPropertySymbol property)
                {
                    for (IPropertySymbol? current = property; current != null; current = current.OverriddenProperty)
                    {
                        foreach (AttributeData data in current.GetAttributes())
                        {
                            if (ReferenceEquals(current, property) || IsInherited(data)) yield return data;
                        }
                    }
                }
                else
                {
                    foreach (AttributeData data in symbol.GetAttributes()) yield return data;
                }
            }

            private IEnumerable<AttributeData> GetTypeAttributes(INamedTypeSymbol type)
            {
                for (INamedTypeSymbol? current = type; current != null; current = current.BaseType)
                {
                    foreach (AttributeData data in current.GetAttributes())
                    {
                        if (ReferenceEquals(current, type) || IsInherited(data)) yield return data;
                    }
                }
            }

            private bool IsInherited(AttributeData data)
            {
                if (data.AttributeClass == null || _attributeUsage == null)
                {
                    return true;
                }

                for (INamedTypeSymbol? current = data.AttributeClass; current != null; current = current.BaseType)
                {
                    AttributeData? usage = current.GetAttributes().FirstOrDefault(x => SymbolEqualityComparer.Default.Equals(x.AttributeClass, _attributeUsage));

                    if (usage != null)
                    {
                        TypedConstant inherited = usage.NamedArguments.FirstOrDefault(x => x.Key == "Inherited").Value;
                        return inherited.Value is not false;
                    }
                }

                return true;
            }

            private string FormatAttributes(IEnumerable<AttributeData> attributes)
            {
                List<string> items = new List<string>();

                foreach (AttributeData data in attributes)
                {
                    string? text = FormatAttribute(data);

                    if (text != null)
                    {
                        items.Add(text);
                    }
                }

                return items.Count == 0 ? "global::System.Array.Empty<global::System.Attribute>()" : "new global::System.Attribute[] { " + string.Join(", ", items) + " }";
            }

            private string? FormatAttribute(AttributeData data)
            {
                INamedTypeSymbol? attributeClass = data.AttributeClass;

                if (attributeClass == null || data.AttributeConstructor == null || !IsAccessible(attributeClass) || attributeClass.IsAbstract ||
                    SymbolEqualityComparer.Default.Equals(attributeClass, _attribute))
                {
                    return null;
                }

                string ns = attributeClass.ContainingNamespace.ToDisplayString();

                if (IgnoredAttributeNamespaces.Any(x => ns == x || ns.StartsWith(x + ".", System.StringComparison.Ordinal)))
                {
                    return null;
                }

                List<string> arguments = new List<string>();
                IMethodSymbol constructor = data.AttributeConstructor;

                for (int i = 0; i < data.ConstructorArguments.Length; i++)
                {
                    string? value = FormatConstant(data.ConstructorArguments[i]);

                    if (value == null)
                    {
                        return null;
                    }

                    IParameterSymbol parameter = constructor.Parameters[System.Math.Min(i, constructor.Parameters.Length - 1)];
                    arguments.Add($"({Fq(parameter.Type)}){value}");
                }

                List<string> named = new List<string>();

                foreach (KeyValuePair<string, TypedConstant> pair in data.NamedArguments)
                {
                    string? value = FormatConstant(pair.Value);

                    if (value == null)
                    {
                        return null;
                    }

                    named.Add($"{pair.Key} = {value}");
                }

                string result = $"new {Fq(attributeClass)}({string.Join(", ", arguments)})";

                if (named.Count > 0)
                {
                    result += " { " + string.Join(", ", named) + " }";
                }

                return result;
            }

            private string? FormatConstant(TypedConstant constant)
            {
                switch (constant.Kind)
                {
                    case TypedConstantKind.Array:
                        {
                            if (constant.IsNull)
                            {
                                return "null";
                            }

                            ITypeSymbol elementType = ((IArrayTypeSymbol)constant.Type!).ElementType;
                            List<string> items = new List<string>();

                            foreach (TypedConstant item in constant.Values)
                            {
                                string? text = FormatConstant(item);

                                if (text == null)
                                {
                                    return null;
                                }

                                items.Add($"({Fq(elementType)}){text}");
                            }

                            return $"new {Fq(elementType)}[] {{ {string.Join(", ", items)} }}";
                        }
                    case TypedConstantKind.Type:
                        {
                            if (constant.Value is not INamedTypeSymbol typeValue)
                            {
                                return constant.IsNull ? "null" : null;
                            }

                            return IsTypeReferenceable(typeValue) ? $"typeof({Fq(typeValue)})" : null;
                        }
                    case TypedConstantKind.Enum:
                        return $"({Fq(constant.Type!)}){FormatNumber(constant.Value)}";
                    default:
                        return FormatPrimitive(constant.Value);
                }
            }

            private bool IsTypeReferenceable(INamedTypeSymbol type)
            {
                if (type.IsGenericType && type.IsUnboundGenericType)
                {
                    return false;
                }

                return IsAccessible(type.OriginalDefinition) || type.IsGenericType && type.TypeArguments.All(x => x is INamedTypeSymbol named && IsTypeReferenceable(named)) &&
                    IsAccessibleIgnoringGenerics(type);
            }

            private bool IsAccessibleIgnoringGenerics(INamedTypeSymbol symbol)
            {
                for (INamedTypeSymbol? current = symbol; current != null; current = current.ContainingType)
                {
                    if (current.DeclaredAccessibility != Accessibility.Public &&
                        !(current.DeclaredAccessibility == Accessibility.Internal && SymbolEqualityComparer.Default.Equals(current.ContainingAssembly, _compilation.Assembly)))
                    {
                        return false;
                    }
                }

                return true;
            }

            private static string FormatNumber(object? value)
            {
                string text = System.Convert.ToString(value, CultureInfo.InvariantCulture) ?? "0";
                return text.StartsWith("-", System.StringComparison.Ordinal) ? "(" + text + ")" : text;
            }

            private static string? FormatPrimitive(object? value)
            {
                switch (value)
                {
                    case null:
                        return "null";
                    case string s:
                        return SymbolDisplay.FormatLiteral(s, true);
                    case char c:
                        return SymbolDisplay.FormatLiteral(c, true);
                    case bool b:
                        return b ? "true" : "false";
                    case float f:
                        if (float.IsNaN(f)) return "float.NaN";
                        if (float.IsPositiveInfinity(f)) return "float.PositiveInfinity";
                        if (float.IsNegativeInfinity(f)) return "float.NegativeInfinity";
                        return "(" + f.ToString("R", CultureInfo.InvariantCulture) + "F)";
                    case double d:
                        if (double.IsNaN(d)) return "double.NaN";
                        if (double.IsPositiveInfinity(d)) return "double.PositiveInfinity";
                        if (double.IsNegativeInfinity(d)) return "double.NegativeInfinity";
                        return "(" + d.ToString("R", CultureInfo.InvariantCulture) + "D)";
                    case long l:
                        return "(" + l.ToString(CultureInfo.InvariantCulture) + "L)";
                    case ulong ul:
                        return ul.ToString(CultureInfo.InvariantCulture) + "UL";
                    case uint ui:
                        return ui.ToString(CultureInfo.InvariantCulture) + "U";
                    case int i:
                        return "(" + i.ToString(CultureInfo.InvariantCulture) + ")";
                    case byte:
                        return "(byte)" + FormatNumber(value);
                    case sbyte:
                        return "(sbyte)" + FormatNumber(value);
                    case short:
                        return "(short)" + FormatNumber(value);
                    case ushort:
                        return "(ushort)" + FormatNumber(value);
                    default:
                        return null;
                }
            }

            // Enum members with [Description] or [Category]

            private List<INamedTypeSymbol> CollectEnums()
            {
                return GetTypes(_compilation.Assembly.GlobalNamespace)
                    .Where(x => x.TypeKind == TypeKind.Enum && IsAccessible(x) && x.GetMembers().OfType<IFieldSymbol>().Any(f => f.HasConstantValue && GetEnumInfo(f) != null))
                    .OrderBy(x => Fq(x), System.StringComparer.Ordinal)
                    .ToList();
            }

            private (string? Description, string? Category)? GetEnumInfo(IFieldSymbol field)
            {
                string? description = null;
                string? category = null;

                foreach (AttributeData data in field.GetAttributes())
                {
                    if (data.ConstructorArguments.Length == 1 && data.ConstructorArguments[0].Value is string text)
                    {
                        if (_description != null && Inherits(data.AttributeClass, _description)) description ??= text;
                        else if (_category != null && Inherits(data.AttributeClass, _category)) category ??= text;
                    }
                }

                return description == null && category == null ? null : (description, category);
            }

            private static bool Inherits(INamedTypeSymbol? type, INamedTypeSymbol baseType)
            {
                for (INamedTypeSymbol? current = type; current != null; current = current.BaseType)
                {
                    if (SymbolEqualityComparer.Default.Equals(current, baseType)) return true;
                }

                return false;
            }

            private void AppendEnums(StringBuilder sb, List<INamedTypeSymbol> enums)
            {
                sb.AppendLine();
                sb.AppendLine("        private static (string Description, string Category)? ResolveEnum(global::System.Type type, string name)");
                sb.AppendLine("        {");

                foreach (INamedTypeSymbol enumType in enums)
                {
                    sb.AppendLine($"            if (type == typeof({Fq(enumType)}))");
                    sb.AppendLine("            {");
                    sb.AppendLine("                switch (name)");
                    sb.AppendLine("                {");

                    foreach (IFieldSymbol field in enumType.GetMembers().OfType<IFieldSymbol>().Where(x => x.HasConstantValue))
                    {
                        (string? Description, string? Category)? info = GetEnumInfo(field);

                        if (info != null)
                        {
                            string description = info.Value.Description == null ? "null" : SymbolDisplay.FormatLiteral(info.Value.Description, true);
                            string category = info.Value.Category == null ? "null" : SymbolDisplay.FormatLiteral(info.Value.Category, true);
                            sb.AppendLine($"                    case \"{field.Name}\": return ({description}, {category});");
                        }
                    }

                    sb.AppendLine("                }");
                    sb.AppendLine();
                    sb.AppendLine("                return null;");
                    sb.AppendLine("            }");
                    sb.AppendLine();
                }

                sb.AppendLine("            return null;");
                sb.AppendLine("        }");
            }
        }
    }
}
