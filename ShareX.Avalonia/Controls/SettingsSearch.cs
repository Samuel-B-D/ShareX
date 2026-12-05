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

using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using System.Collections;

namespace ShareX.AvaloniaUI.Controls;

public sealed class SettingsSearch : AvaloniaObject
{
    public static readonly AttachedProperty<string?> PageIdProperty =
        AvaloniaProperty.RegisterAttached<SettingsSearch, Control, string?>("PageId");

    public static readonly AttachedProperty<bool> IsPageTitleProperty =
        AvaloniaProperty.RegisterAttached<SettingsSearch, Control, bool>("IsPageTitle");

    public static readonly AttachedProperty<bool> IsPanelProperty =
        AvaloniaProperty.RegisterAttached<SettingsSearch, Control, bool>("IsPanel");

    public static readonly AttachedProperty<bool> IsAvailabilityContainerProperty =
        AvaloniaProperty.RegisterAttached<SettingsSearch, Control, bool>("IsAvailabilityContainer");

    private static readonly string[] SearchablePropertyNames = ["Text", "Content", "Header", "Watermark"];

    private SettingsSearch()
    {
    }

    public static string? GetPageId(Control control) => control.GetValue(PageIdProperty);
    public static void SetPageId(Control control, string? value) => control.SetValue(PageIdProperty, value);

    public static bool GetIsPageTitle(Control control) => control.GetValue(IsPageTitleProperty);
    public static void SetIsPageTitle(Control control, bool value) => control.SetValue(IsPageTitleProperty, value);

    public static bool GetIsPanel(Control control) => control.GetValue(IsPanelProperty);
    public static void SetIsPanel(Control control, bool value) => control.SetValue(IsPanelProperty, value);

    public static bool GetIsAvailabilityContainer(Control control) => control.GetValue(IsAvailabilityContainerProperty);
    public static void SetIsAvailabilityContainer(Control control, bool value) => control.SetValue(IsAvailabilityContainerProperty, value);

    internal static void Apply(Control root, IEnumerable<SettingsNavigationItem> navigationItems, string? query)
    {
        query ??= string.Empty;
        SettingsNavigationItem[] flattenedItems = Flatten(navigationItems).ToArray();

        foreach (Control page in root.GetLogicalDescendants().OfType<Control>().Where(x => !string.IsNullOrEmpty(GetPageId(x))))
        {
            string pageId = GetPageId(page)!;
            SettingsNavigationItem? navigationItem = flattenedItems.FirstOrDefault(x => x.Id == pageId);
            if (navigationItem == null)
            {
                continue;
            }

            string pageTitle = page.GetLogicalDescendants()
                .OfType<Control>()
                .FirstOrDefault(GetIsPageTitle) is { } titleControl
                ? GetDisplayedSearchText(titleControl)
                : navigationItem.Title;

            Control[] panels = page.GetLogicalDescendants()
                .OfType<Control>()
                .Where(GetIsPanel)
                .Where(x => !HasPanelAncestor(x, page))
                .ToArray();

            List<string> pageSearchText = [pageTitle, GetItemsSourceSearchText(page)];

            foreach (Control panel in panels)
            {
                bool isAvailable = IsPanelAvailable(panel, page);
                string panelSearchText = GetDisplayedSearchText(panel);

                if (isAvailable)
                {
                    pageSearchText.Add(panelSearchText);
                }

                panel.IsVisible = isAvailable && Matches(string.Join(' ', pageTitle, panelSearchText), query);
            }

            navigationItem.UpdateSearchText(string.Join(' ', pageSearchText));
        }
    }

    private static bool HasPanelAncestor(Control panel, Control page)
    {
        ILogical? ancestor = panel.GetLogicalParent();

        while (ancestor != null && ancestor != page)
        {
            if (ancestor is Control control && GetIsPanel(control))
            {
                return true;
            }

            ancestor = ancestor.GetLogicalParent();
        }

        return false;
    }

    private static bool IsPanelAvailable(Control panel, Control page)
    {
        ILogical? ancestor = panel.GetLogicalParent();

        while (ancestor != null && ancestor != page)
        {
            if (ancestor is Control control && GetIsAvailabilityContainer(control) && !control.IsVisible)
            {
                return false;
            }

            ancestor = ancestor.GetLogicalParent();
        }

        return true;
    }

    private static string GetDisplayedSearchText(Control root)
    {
        List<string> values = [];
        AddDisplayedText(root, values);
        AddItemsSourceText(root, values);

        foreach (Control control in root.GetLogicalDescendants().OfType<Control>().Where(x => IsSearchAvailable(x, root)))
        {
            AddDisplayedText(control, values);
            AddItemsSourceText(control, values);
        }

        return string.Join(' ', values);
    }

    private static void AddDisplayedText(Control control, List<string> values)
    {
        foreach (string name in SearchablePropertyNames)
        {
            if (control is TextBox && name == "Text")
            {
                continue;
            }

            // Text, Content, Header and Watermark are Avalonia properties on the framework controls and on the ShareX controls
            // that have them. Reading them through the property system needs no CLR reflection, which the trimmer cannot follow.
            AvaloniaProperty? avaloniaProperty = AvaloniaPropertyRegistry.Instance.FindRegistered(control, name);

            if (avaloniaProperty != null && control.GetValue(avaloniaProperty) is string text && !string.IsNullOrWhiteSpace(text))
            {
                values.Add(text);
            }
        }
    }

    private static string GetItemsSourceSearchText(Control root)
    {
        List<string> values = [];
        AddItemsSourceText(root, values);

        foreach (ItemsControl itemsControl in root.GetLogicalDescendants().OfType<ItemsControl>().Where(x => IsSearchAvailable(x, root)))
        {
            AddItemsSourceText(itemsControl, values);
        }

        return string.Join(' ', values);
    }

    private static bool IsSearchAvailable(Control control, Control root)
    {
        ILogical? current = control;

        while (current != null && current != root)
        {
            if (current is Control candidate && GetIsAvailabilityContainer(candidate) && !candidate.IsVisible)
            {
                return false;
            }

            current = current.GetLogicalParent();
        }

        return true;
    }

    private static void AddItemsSourceText(Control control, List<string> values)
    {
        if (control is ItemsControl { ItemsSource: IEnumerable items })
        {
            AddSearchableItemText(items, values, 0);
        }
    }

    private static void AddSearchableItemText(object? value, List<string> values, int depth)
    {
        if (value == null || depth > 4)
        {
            return;
        }

        if (value is string text)
        {
            if (!string.IsNullOrWhiteSpace(text))
            {
                values.Add(text);
            }

            return;
        }

        if (value is IEnumerable items)
        {
            foreach (object? item in items)
            {
                AddSearchableItemText(item, values, depth + 1);
            }

            return;
        }

        // The items of the settings pages are options (records such as EnumOption and ChoiceOption) that show their title in
        // ToString(). The string properties used to be found with PropertyInfo, which the trimmer cannot follow, so items that
        // keep the default ToString() (the type name) are not searched.
        string? itemText = null;

        try
        {
            itemText = value.ToString();
        }
        catch (Exception)
        {
            // A custom item should not be able to break settings search.
        }

        if (!string.IsNullOrWhiteSpace(itemText) && itemText != value.GetType().ToString())
        {
            values.Add(itemText);
        }
    }

    private static bool Matches(string searchText, string query)
    {
        string[] terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return terms.Length == 0 || terms.All(term => searchText.Contains(term, StringComparison.CurrentCultureIgnoreCase));
    }

    private static IEnumerable<SettingsNavigationItem> Flatten(IEnumerable<SettingsNavigationItem> items)
    {
        foreach (SettingsNavigationItem item in items)
        {
            yield return item;

            foreach (SettingsNavigationItem child in Flatten(item.Children))
            {
                yield return child;
            }
        }
    }
}
