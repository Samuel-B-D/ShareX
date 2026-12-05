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

using ShareX.Generated;

namespace ShareX.ImageEditor.Core.ImageEffects;

/// <summary>
/// The effects and effect enums of this assembly, generated at build time by ShareX.Roslyn. Replaces
/// <c>Assembly.GetTypes()</c> and <c>Activator.CreateInstance</c>, which need every type and constructor to be kept by the
/// trimmer and are not available to NativeAOT otherwise.
/// </summary>
public static partial class ImageEffectTypes
{
    [GenerateTypeFactories]
    private static partial (Type Type, Func<ImageEffectBase> Create)[] GetEffectFactories();

    [GenerateEnumTypes]
    private static partial Type[] GetEnumTypes();

    private static readonly Lazy<IReadOnlyList<(Type Type, Func<ImageEffectBase> Create)>> _effects = new(() => GetEffectFactories());
    private static readonly Lazy<Dictionary<string, Type>> _enums = new(() => GetEnumTypes().ToDictionary(x => x.FullName ?? x.Name));

    /// <summary>A factory for every concrete effect with a parameterless constructor.</summary>
    public static IReadOnlyList<(Type Type, Func<ImageEffectBase> Create)> Effects => _effects.Value;

    /// <summary>Finds an enum of this assembly by its full name, for example the enums of effect parameters saved in a project.</summary>
    public static Type? FindEnum(string fullName) => _enums.Value.GetValueOrDefault(fullName);

    /// <summary>Creates a new instance of an effect type returned by <see cref="Effects"/>, null for other types.</summary>
    public static ImageEffectBase? Create(Type effectType)
    {
        foreach ((Type type, Func<ImageEffectBase> create) in Effects)
        {
            if (type == effectType)
            {
                return create();
            }
        }

        return null;
    }
}
