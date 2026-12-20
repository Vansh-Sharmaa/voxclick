using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace VoxClick.Windows;

/// <summary>One clickable UI Automation element, sent to the model for grounding.</summary>
internal sealed class UiaElementInfo
{
    public int Id { get; init; }
    public string Name { get; init; } = "";
    public string Role { get; init; } = "";
    public int X { get; init; }
    public int Y { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }

    // Workflow state checks (`expect checked Send`). Null when the control
    // cannot report that state, so a missing state is never read as false.
    public bool? Checked { get; init; }
    public bool? Selected { get; init; }
    public bool? Expanded { get; init; }
}

/// <summary>
/// Native UI Automation speed layer: resolves "click &lt;button name&gt;" to the
/// centre of the matching control in the foreground window without sending a
/// screenshot to a model. Returns false when no control matches, so the caller
/// can fall back to OCR and then to the vision agent.
/// Uses the built-in Windows UIA COM server directly, so it adds no runtime
/// dependency beyond the base .NET runtime.
/// </summary>
internal static class UiaLocator
{
    // UIA property ids (UIAutomationClient.h)
    private const int UiaBoundingRectanglePropertyId = 30001;
    private const int UiaControlTypePropertyId = 30003;
    private const int UiaNamePropertyId = 30005;
    private const int UiaIsOffscreenPropertyId = 30022;
    private const int UiaExpandCollapseStatePropertyId = 30070; // 1 = Expanded
    private const int UiaSelectionItemIsSelectedPropertyId = 30079;
    private const int UiaToggleStatePropertyId = 30086; // 1 = On, 2 = Off, 0 = Indeterminate

    private const int TreeScopeDescendants = 4;

    // Clickable control types, most likely first. UIA control type ids.
    private static readonly int[] ClickableTypes =
    {
        50000, // Button
        50005, // Hyperlink
        50011, // MenuItem
        50019, // TabItem
        50002, // CheckBox
        50013, // RadioButton
        50007, // ListItem
        50024, // TreeItem
        50031, // SplitButton
        50003, // ComboBox
        50004  // Edit
    };

    [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomation
    {
        // Slots 1-20 are declared only to keep the vtable positions right.
        void _CompareElements();
        void _CompareRuntimeIds();
        [PreserveSig] int GetRootElement(out IUIAutomationElement root);
        [PreserveSig] int ElementFromHandle(IntPtr hwnd, out IUIAutomationElement element);
        void _ElementFromPoint();
        [PreserveSig] int GetFocusedElement(out IUIAutomationElement element);
        void _GetRootElementBuildCache();
        void _ElementFromHandleBuildCache();
        void _ElementFromPointBuildCache();
        void _GetFocusedElementBuildCache();
        void _CreateTreeWalker();
        void _get_ControlViewWalker();
        void _get_ContentViewWalker();
        void _get_RawViewWalker();
        void _get_RawViewCondition();
        void _get_ControlViewCondition();
        void _get_ContentViewCondition();
        void _CreateCacheRequest();
        [PreserveSig] int CreateTrueCondition(out IntPtr condition);
        void _CreateFalseCondition();
        [PreserveSig] int CreatePropertyCondition(int propertyId, [MarshalAs(UnmanagedType.Struct)] object value, out IntPtr condition);
        void _CreatePropertyConditionEx();
        [PreserveSig] int CreateAndCondition(IntPtr condition1, IntPtr condition2, out IntPtr combinedCondition);
    }

    [ComImport, Guid("14314595-b4bc-4055-95f2-58f2e42c9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElementArray
    {
        [PreserveSig] int get_Length(out int length);
        [PreserveSig] int GetElement(int index, out IUIAutomationElement element);
    }

    [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElement
    {
        // Slots 1-7 are placeholders so GetCurrentPropertyValue sits at slot 8.
        void _SetFocus();
        void _GetRuntimeId();
        [PreserveSig] int FindFirst(int scope, IntPtr condition, out IUIAutomationElement found);
        [PreserveSig] int FindAll(int scope, IntPtr condition, out IUIAutomationElementArray found);
        void _FindFirstBuildCache();
        void _FindAllBuildCache();
        void _BuildUpdatedCache();
        [PreserveSig] int GetCurrentPropertyValue(int propertyId, [MarshalAs(UnmanagedType.Struct)] out object value);
    }

    /// <summary>
    /// Finds the control named by <paramref name="label"/> in the foreground
    /// window (then the whole desktop) and returns the centre of its bounds in
    /// physical screen pixels.
    /// </summary>
    public static bool TryLocate(string label, out int screenX, out int screenY, out string matchedName)
    {
        screenX = 0;
        screenY = 0;
        matchedName = string.Empty;

        var variants = UiaMatch.NameVariants(label);
        if (variants.Length == 0) return false;

        var comInitialized = false;
        IUIAutomation? uia = null;
        IUIAutomationElement? foreground = null;
        IUIAutomationElement? root = null;
        try
        {
            var hrInit = CoInitializeEx(IntPtr.Zero, 0x0 /* COINIT_MULTITHREADED */);
            comInitialized = hrInit is 0 or 1;

            var clsid = new Guid("ff48dba4-60ef-4201-aa87-54103eef594e");
            var type = Type.GetTypeFromCLSID(clsid);
            if (type == null) return false;
            uia = Activator.CreateInstance(type) as IUIAutomation;
            if (uia == null) return false;

            // The window the user is looking at first; the desktop root only
            // as a fallback (taskbar, Start menu, notifications).
            var fgHwnd = GetForegroundWindow();
            if (fgHwnd != IntPtr.Zero && uia.ElementFromHandle(fgHwnd, out foreground) == 0 && foreground != null)
            {
                if (TrySearch(uia, foreground, variants, out screenX, out screenY, out matchedName))
                {
                    return true;
                }

                Release(foreground);
                foreground = null;
            }

            if (uia.GetRootElement(out root) == 0 && root != null)
            {
                if (TrySearch(uia, root, variants, out screenX, out screenY, out matchedName))
                {
                    return true;
                }
            }

            return false;
        }
        catch
        {
            return false;
        }
        finally
        {
            Release(foreground);
            Release(root);
            Release(uia);
            if (comInitialized) CoUninitialize();
        }
    }

    /// <summary>
    /// Lists clickable controls in the foreground window so the vision model can
    /// point at an element id instead of guessing coordinates. Returns an empty
    /// list on any failure.
    /// </summary>
    public static List<UiaElementInfo> CollectClickable(int max = 80)
    {
        var result = new List<UiaElementInfo>();
        if (max <= 0) return result;

        var comInitialized = false;
        IUIAutomation? uia = null;
        IUIAutomationElement? root = null;
        IUIAutomationElementArray? array = null;
        IntPtr trueCondition = IntPtr.Zero;
        try
        {
            var hrInit = CoInitializeEx(IntPtr.Zero, 0x0 /* COINIT_MULTITHREADED */);
            comInitialized = hrInit is 0 or 1;

            var type = Type.GetTypeFromCLSID(new Guid("ff48dba4-60ef-4201-aa87-54103eef594e"));
            if (type == null) return result;
            uia = Activator.CreateInstance(type) as IUIAutomation;
            if (uia == null) return result;

            var fgHwnd = GetForegroundWindow();
            if (fgHwnd == IntPtr.Zero) return result;
            if (uia.ElementFromHandle(fgHwnd, out root) != 0 || root == null) return result;
            if (uia.CreateTrueCondition(out trueCondition) != 0 || trueCondition == IntPtr.Zero) return result;
            if (root.FindAll(TreeScopeDescendants, trueCondition, out array) != 0 || array == null) return result;
            if (array.get_Length(out var length) != 0 || length <= 0) return result;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var id = 0;
            // Bound the walk so a huge app tree cannot stall a step.
            var limit = Math.Min(length, 1500);
            for (var i = 0; i < limit && result.Count < max; i++)
            {
                if (array.GetElement(i, out var el) != 0 || el == null) continue;
                try
                {
                    if (ReadInt(el, UiaControlTypePropertyId) is not int controlType || !UiaMatch.IsClickable(controlType))
                    {
                        continue;
                    }
                    if (ReadBool(el, UiaIsOffscreenPropertyId) == true) continue;

                    var name = (ReadString(el, UiaNamePropertyId) ?? string.Empty).Trim();
                    if (name.Length == 0) continue;
                    if (!TryReadRect(el, out var left, out var top, out var width, out var height)) continue;
                    if (width < 2 || height < 2) continue;

                    var key = $"{name}|{controlType}|{left}|{top}|{width}|{height}";
                    if (!seen.Add(key)) continue;

                    id++;
                    result.Add(new UiaElementInfo
                    {
                        Id = id,
                        Name = name.Length > 80 ? name[..80] : name,
                        Role = RoleFor(controlType),
                        X = left,
                        Y = top,
                        Width = width,
                        Height = height,
                        Checked = controlType == 50002 ? ReadToggle(el) : null,
                        Selected = controlType is 50013 or 50019 ? ReadBool(el, UiaSelectionItemIsSelectedPropertyId) : null,
                        Expanded = controlType is 50011 or 50024 ? ReadExpanded(el) : null,
                    });
                }
                finally
                {
                    Release(el);
                }
            }

            return result;
        }
        catch
        {
            return result;
        }
        finally
        {
            Release(array);
            Release(root);
            Release(uia);
            if (trueCondition != IntPtr.Zero) Marshal.Release(trueCondition);
            if (comInitialized) CoUninitialize();
        }
    }

    private static string RoleFor(int controlType) => controlType switch
    {
        50000 => "button",
        50005 => "link",
        50011 => "menu",
        50019 => "tab",
        50002 => "checkbox",
        50013 => "radio",
        50007 => "listitem",
        50024 => "treeitem",
        50031 => "splitbutton",
        50003 => "combobox",
        50004 => "edit",
        _ => "control",
    };

    private static bool TrySearch(
        IUIAutomation uia,
        IUIAutomationElement scopeRoot,
        string[] variants,
        out int screenX,
        out int screenY,
        out string matchedName)
    {
        screenX = 0;
        screenY = 0;
        matchedName = string.Empty;

        foreach (var variant in variants)
        {
            if (!FindWithName(uia, scopeRoot, variant, out var found) || found == null)
            {
                continue;
            }

            try
            {
                if (ReadInt(found, UiaControlTypePropertyId) is int ct && !UiaMatch.IsClickable(ct))
                {
                    continue;
                }

                if (ReadBool(found, UiaIsOffscreenPropertyId) == true)
                {
                    continue;
                }

                if (!TryReadRect(found, out var left, out var top, out var width, out var height))
                {
                    continue;
                }

                screenX = left + width / 2;
                screenY = top + height / 2;
                matchedName = ReadString(found, UiaNamePropertyId) ?? variant;
                return true;
            }
            finally
            {
                Release(found);
            }
        }

        return false;
    }

    private static bool FindWithName(
        IUIAutomation uia,
        IUIAutomationElement scopeRoot,
        string name,
        out IUIAutomationElement? found)
    {
        found = null;
        IntPtr nameCondition = IntPtr.Zero;
        try
        {
            if (uia.CreatePropertyCondition(UiaNamePropertyId, name, out nameCondition) != 0 ||
                nameCondition == IntPtr.Zero)
            {
                return false;
            }

            foreach (var controlType in ClickableTypes)
            {
                IntPtr typeCondition = IntPtr.Zero;
                IntPtr combined = IntPtr.Zero;
                try
                {
                    if (uia.CreatePropertyCondition(UiaControlTypePropertyId, controlType, out typeCondition) != 0 ||
                        typeCondition == IntPtr.Zero)
                    {
                        continue;
                    }

                    if (uia.CreateAndCondition(nameCondition, typeCondition, out combined) != 0 ||
                        combined == IntPtr.Zero)
                    {
                        continue;
                    }

                    var hr = scopeRoot.FindFirst(TreeScopeDescendants, combined, out var hit);
                    if (hr == 0 && hit != null)
                    {
                        found = hit;
                        return true;
                    }
                }
                finally
                {
                    if (combined != IntPtr.Zero) Marshal.Release(combined);
                    if (typeCondition != IntPtr.Zero) Marshal.Release(typeCondition);
                }
            }

            return false;
        }
        finally
        {
            if (nameCondition != IntPtr.Zero) Marshal.Release(nameCondition);
        }
    }

    private static object? ReadProperty(IUIAutomationElement element, int propertyId)
    {
        try
        {
            return element.GetCurrentPropertyValue(propertyId, out var value) == 0 ? value : null;
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadString(IUIAutomationElement element, int propertyId) =>
        ReadProperty(element, propertyId) as string;

    private static int? ReadInt(IUIAutomationElement element, int propertyId)
    {
        var value = ReadProperty(element, propertyId);
        try
        {
            return value is int i ? i : value is long l ? (int)l : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool? ReadBool(IUIAutomationElement element, int propertyId)
    {
        var value = ReadProperty(element, propertyId);
        return value is bool b ? b : null;
    }

    // ToggleState: 1 = On, 2 = Off, 0 = Indeterminate (unknown, never false).
    private static bool? ReadToggle(IUIAutomationElement element)
    {
        var state = ReadInt(element, UiaToggleStatePropertyId);
        return state switch
        {
            1 => true,
            2 => false,
            _ => null,
        };
    }

    // ExpandCollapseState: 1 = Expanded, anything else collapses to false;
    // a control that does not respond stays unknown.
    private static bool? ReadExpanded(IUIAutomationElement element) =>
        ReadInt(element, UiaExpandCollapseStatePropertyId) is int state ? state == 1 : null;

    private static bool TryReadRect(
        IUIAutomationElement element,
        out int left,
        out int top,
        out int width,
        out int height)
    {
        left = 0;
        top = 0;
        width = 0;
        height = 0;

        // BoundingRectangle comes back as a 4-double array: left, top, width, height.
        if (ReadProperty(element, UiaBoundingRectanglePropertyId) is not Array rect || rect.Length < 4)
        {
            return false;
        }

        try
        {
            left = (int)Math.Round(Convert.ToDouble(rect.GetValue(0)));
            top = (int)Math.Round(Convert.ToDouble(rect.GetValue(1)));
            width = (int)Math.Round(Convert.ToDouble(rect.GetValue(2)));
            height = (int)Math.Round(Convert.ToDouble(rect.GetValue(3)));
        }
        catch
        {
            return false;
        }

        return width > 0 && height > 0;
    }

    private static void Release(object? comObject)
    {
        if (comObject == null) return;
        try
        {
            if (Marshal.IsComObject(comObject))
            {
                Marshal.FinalReleaseComObject(comObject);
            }
        }
        catch
        {
            // Already released or not an RCW: nothing to do.
        }
    }

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr reserved, uint coInit);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
}
