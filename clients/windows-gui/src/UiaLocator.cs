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
    public string AutomationId { get; init; } = "";
    public string ClassName { get; init; } = "";
    public bool? Enabled { get; init; }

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
    private const int UiaIsEnabledPropertyId = 30010;
    private const int UiaAutomationIdPropertyId = 30011;
    private const int UiaClassNamePropertyId = 30012;
    private const int UiaIsOffscreenPropertyId = 30022;
    private const int UiaExpandCollapseStatePropertyId = 30070; // 1 = Expanded
    private const int UiaSelectionItemIsSelectedPropertyId = 30079;
    private const int UiaToggleStatePropertyId = 30086; // 1 = On, 2 = Off, 0 = Indeterminate

    private const int PatternInvoke = 10000;
    private const int PatternValue = 10002;
    private const int PatternRangeValue = 10003;
    private const int PatternScroll = 10004;
    private const int PatternExpandCollapse = 10005;
    private const int PatternSelectionItem = 10010;
    private const int PatternToggle = 10015;

    private const int ScrollAmountLargeDecrement = 0;
    private const int ScrollAmountSmallDecrement = 1;
    private const int ScrollAmountNoAmount = 2;
    private const int ScrollAmountLargeIncrement = 3;
    private const int ScrollAmountSmallIncrement = 4;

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
        [PreserveSig] int SetFocus();
        void _GetRuntimeId();
        [PreserveSig] int FindFirst(int scope, IntPtr condition, out IUIAutomationElement found);
        [PreserveSig] int FindAll(int scope, IntPtr condition, out IUIAutomationElementArray found);
        void _FindFirstBuildCache();
        void _FindAllBuildCache();
        void _BuildUpdatedCache();
        [PreserveSig] int GetCurrentPropertyValue(int propertyId, [MarshalAs(UnmanagedType.Struct)] out object value);
        // Slots 9-13 keep GetCurrentPattern at its real vtable position.
        void _GetCurrentPropertyValueEx();
        void _GetCachedPropertyValue();
        void _GetCachedPropertyValueEx();
        void _GetCurrentPatternAs();
        void _GetCachedPatternAs();
        [PreserveSig] int GetCurrentPattern(int patternId, out IntPtr pattern);
    }

    [ComImport, Guid("fb377fbe-8ea6-46d5-9c73-6499642d3059"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationInvokePattern
    {
        [PreserveSig] int Invoke();
    }

    [ComImport, Guid("a94cd8b1-0844-4cd6-9d2d-640537ab39e9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationValuePattern
    {
        [PreserveSig] int SetValue([MarshalAs(UnmanagedType.BStr)] string value);
    }

    [ComImport, Guid("59213f4f-7346-49e5-b120-80555987a148"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationRangeValuePattern
    {
        [PreserveSig] int SetValue(double value);
    }

    [ComImport, Guid("94cf8058-9b8d-4ab9-8bfd-4cd0a33c8c70"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationTogglePattern
    {
        [PreserveSig] int Toggle();
    }

    [ComImport, Guid("a8efa66a-0fda-421a-9194-38021f3578ea"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationSelectionItemPattern
    {
        [PreserveSig] int Select();
    }

    [ComImport, Guid("619be086-1f4e-4ee4-bafa-210128738730"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationExpandCollapsePattern
    {
        [PreserveSig] int Expand();
        [PreserveSig] int Collapse();
    }

    [ComImport, Guid("88f4d42a-e881-459d-a77c-73bbbb7e02dc"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationScrollPattern
    {
        [PreserveSig] int Scroll(int horizontalAmount, int verticalAmount);
        [PreserveSig] int SetScrollPercent(double horizontalPercent, double verticalPercent);
    }

    internal enum UiaOperationKind
    {
        Invoke,
        SetValue,
        Toggle,
        Select,
        Expand,
        Collapse,
        Focus,
        Scroll,
    }

    /// <summary>Pure operation alias and scroll/toggle mapping, shared with tests.</summary>
    internal static class UiaActionPolicy
    {
        public static bool TryParse(string? operation, out UiaOperationKind kind)
        {
            switch ((operation ?? "invoke").Trim().ToLowerInvariant())
            {
                case "":
                case "invoke":
                case "click":
                case "press":
                case "activate":
                case "tap":
                case "default":
                    kind = UiaOperationKind.Invoke;
                    return true;
                case "set_value":
                case "setvalue":
                case "set-value":
                case "set_text":
                case "set-text":
                case "fill":
                case "write":
                case "edit":
                case "set":
                    kind = UiaOperationKind.SetValue;
                    return true;
                case "toggle":
                case "check":
                case "uncheck":
                    kind = UiaOperationKind.Toggle;
                    return true;
                case "select":
                case "choose":
                    kind = UiaOperationKind.Select;
                    return true;
                case "expand":
                case "open":
                    kind = UiaOperationKind.Expand;
                    return true;
                case "collapse":
                case "close":
                    kind = UiaOperationKind.Collapse;
                    return true;
                case "focus":
                    kind = UiaOperationKind.Focus;
                    return true;
                case "scroll":
                case "scroll_down":
                case "scroll_up":
                case "scroll_left":
                case "scroll_right":
                case "page_down":
                case "page_up":
                case "scroll_top":
                case "scroll_bottom":
                    kind = UiaOperationKind.Scroll;
                    return true;
                default:
                    kind = UiaOperationKind.Invoke;
                    return false;
            }
        }

        public static bool TryResolveToggle(string? operation, out bool? desiredOn)
        {
            switch ((operation ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "check":
                    desiredOn = true;
                    return true;
                case "uncheck":
                    desiredOn = false;
                    return true;
                default:
                    desiredOn = null;
                    return true;
            }
        }

        public static bool TryResolveScroll(string? operation, string? value, out int horizontalAmount, out int verticalAmount)
        {
            horizontalAmount = ScrollAmountNoAmount;
            verticalAmount = ScrollAmountNoAmount;
            var op = (operation ?? string.Empty).Trim().ToLowerInvariant();
            var arg = (value ?? string.Empty).Trim().ToLowerInvariant();
            if (arg.Length == 0)
            {
                arg = op switch
                {
                    "scroll_up" or "page_up" => "up",
                    "scroll_down" or "page_down" => "down",
                    "scroll_left" => "left",
                    "scroll_right" => "right",
                    "scroll_top" => "top",
                    "scroll_bottom" => "bottom",
                    _ => "down",
                };
            }

            var small = arg.StartsWith("small_", StringComparison.Ordinal);
            var dir = small ? arg[6..] : arg;
            if (dir.StartsWith("page_", StringComparison.Ordinal) || dir.StartsWith("large_", StringComparison.Ordinal))
            {
                dir = dir[(dir.IndexOf('_') + 1)..];
            }
            var step = small ? ScrollAmountSmallIncrement : ScrollAmountLargeIncrement;
            var back = small ? ScrollAmountSmallDecrement : ScrollAmountLargeDecrement;
            switch (dir)
            {
                case "down":
                case "vertical_down":
                case "bottom":
                    verticalAmount = step;
                    return true;
                case "up":
                case "vertical_up":
                case "top":
                    verticalAmount = back;
                    return true;
                case "right":
                case "horizontal_right":
                    horizontalAmount = step;
                    return true;
                case "left":
                case "horizontal_left":
                    horizontalAmount = back;
                    return true;
                default:
                    return false;
            }
        }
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
                    var automationId = (ReadString(el, UiaAutomationIdPropertyId) ?? string.Empty).Trim();
                    var className = (ReadString(el, UiaClassNamePropertyId) ?? string.Empty).Trim();
                    result.Add(new UiaElementInfo
                    {
                        Id = id,
                        Name = name.Length > 80 ? name[..80] : name,
                        Role = RoleFor(controlType),
                        X = left,
                        Y = top,
                        Width = width,
                        Height = height,
                        AutomationId = automationId.Length > 80 ? automationId[..80] : automationId,
                        ClassName = className.Length > 80 ? className[..80] : className,
                        Enabled = ReadBool(el, UiaIsEnabledPropertyId),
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

    /// <summary>
    /// Performs a semantic UIA action (invoke, set value, toggle, select,
    /// expand/collapse, focus, scroll) on a target element from the last
    /// snapshot, or by visible name. Returns false with a reason when the
    /// element or pattern is unavailable so the caller can fall back to input.
    /// </summary>
    public static bool TryPerform(
        UiaElementInfo? element,
        string? name,
        string? operation,
        string? value,
        out string detail)
    {
        detail = string.Empty;
        if (!UiaActionPolicy.TryParse(operation, out var kind))
        {
            detail = $"unknown uia operation '{operation}'";
            return false;
        }

        if (element == null && string.IsNullOrWhiteSpace(name))
        {
            detail = "uia action needs an element id or name";
            return false;
        }

        var label = !string.IsNullOrWhiteSpace(element?.Name) ? element!.Name : (name ?? "element");
        var comInitialized = false;
        IUIAutomation? uia = null;
        IUIAutomationElement? target = null;
        IUIAutomationElement? scope = null;
        try
        {
            var hrInit = CoInitializeEx(IntPtr.Zero, 0x0 /* COINIT_MULTITHREADED */);
            comInitialized = hrInit is 0 or 1;

            var type = Type.GetTypeFromCLSID(new Guid("ff48dba4-60ef-4201-aa87-54103eef594e"));
            if (type == null) { detail = "UI Automation is unavailable"; return false; }
            uia = Activator.CreateInstance(type) as IUIAutomation;
            if (uia == null) { detail = "UI Automation is unavailable"; return false; }

            var fgHwnd = GetForegroundWindow();
            if (fgHwnd != IntPtr.Zero && uia.ElementFromHandle(fgHwnd, out scope) == 0 && scope != null)
            {
                FindForTarget(uia, scope, element, name, out target);
                Release(scope);
                scope = null;
            }
            if (target == null && uia.GetRootElement(out scope) == 0 && scope != null)
            {
                FindForTarget(uia, scope, element, name, out target);
                Release(scope);
                scope = null;
            }
            if (target == null)
            {
                detail = $"no UI element matched '{label}'";
                return false;
            }

            if (ReadBool(target, UiaIsEnabledPropertyId) == false)
            {
                detail = $"{label} is disabled";
                return false;
            }

            switch (kind)
            {
                case UiaOperationKind.Focus:
                {
                    var hr = target.SetFocus();
                    if (hr != 0) { detail = $"focus failed on {label} (0x{hr:X8})"; return false; }
                    detail = $"focused {label}";
                    return true;
                }
                case UiaOperationKind.Invoke:
                {
                    var pattern = TryGetPattern<IUIAutomationInvokePattern>(target, PatternInvoke);
                    if (pattern == null) { detail = $"{label} does not support invoke"; return false; }
                    try
                    {
                        var hr = pattern.Invoke();
                        if (hr != 0) { detail = $"invoke failed on {label} (0x{hr:X8})"; return false; }
                    }
                    finally { Release(pattern); }
                    detail = $"invoked {label}";
                    return true;
                }
                case UiaOperationKind.SetValue:
                {
                    var text = value ?? string.Empty;
                    var valuePattern = TryGetPattern<IUIAutomationValuePattern>(target, PatternValue);
                    if (valuePattern != null)
                    {
                        try
                        {
                            var hr = valuePattern.SetValue(text);
                            if (hr != 0) { detail = $"set_value failed on {label} (0x{hr:X8})"; return false; }
                        }
                        finally { Release(valuePattern); }
                        detail = $"set value on {label}";
                        return true;
                    }

                    var rangePattern = TryGetPattern<IUIAutomationRangeValuePattern>(target, PatternRangeValue);
                    if (rangePattern != null)
                    {
                        try
                        {
                            if (!double.TryParse(text, System.Globalization.NumberStyles.Float,
                                    System.Globalization.CultureInfo.InvariantCulture, out var parsed))
                            {
                                detail = $"{label} needs a numeric value";
                                return false;
                            }
                            var hr = rangePattern.SetValue(parsed);
                            if (hr != 0) { detail = $"set_value failed on {label} (0x{hr:X8})"; return false; }
                        }
                        finally { Release(rangePattern); }
                        detail = $"set value on {label}";
                        return true;
                    }

                    detail = $"{label} does not support set_value";
                    return false;
                }
                case UiaOperationKind.Toggle:
                {
                    var pattern = TryGetPattern<IUIAutomationTogglePattern>(target, PatternToggle);
                    if (pattern == null) { detail = $"{label} does not support toggle"; return false; }
                    try
                    {
                        UiaActionPolicy.TryResolveToggle(operation, out var desiredOn);
                        var current = ReadInt(target, UiaToggleStatePropertyId);
                        if (desiredOn is bool want &&
                            ((want && current == 1) || (!want && current == 2)))
                        {
                            detail = $"{label} is already {(want ? "checked" : "unchecked")}";
                            return true;
                        }
                        var hr = pattern.Toggle();
                        if (hr != 0) { detail = $"toggle failed on {label} (0x{hr:X8})"; return false; }
                    }
                    finally { Release(pattern); }
                    detail = $"toggled {label}";
                    return true;
                }
                case UiaOperationKind.Select:
                {
                    var pattern = TryGetPattern<IUIAutomationSelectionItemPattern>(target, PatternSelectionItem);
                    if (pattern == null) { detail = $"{label} does not support select"; return false; }
                    try
                    {
                        var hr = pattern.Select();
                        if (hr != 0) { detail = $"select failed on {label} (0x{hr:X8})"; return false; }
                    }
                    finally { Release(pattern); }
                    detail = $"selected {label}";
                    return true;
                }
                case UiaOperationKind.Expand:
                {
                    var pattern = TryGetPattern<IUIAutomationExpandCollapsePattern>(target, PatternExpandCollapse);
                    if (pattern == null) { detail = $"{label} does not support expand"; return false; }
                    try
                    {
                        var hr = pattern.Expand();
                        if (hr != 0) { detail = $"expand failed on {label} (0x{hr:X8})"; return false; }
                    }
                    finally { Release(pattern); }
                    detail = $"expanded {label}";
                    return true;
                }
                case UiaOperationKind.Collapse:
                {
                    var pattern = TryGetPattern<IUIAutomationExpandCollapsePattern>(target, PatternExpandCollapse);
                    if (pattern == null) { detail = $"{label} does not support collapse"; return false; }
                    try
                    {
                        var hr = pattern.Collapse();
                        if (hr != 0) { detail = $"collapse failed on {label} (0x{hr:X8})"; return false; }
                    }
                    finally { Release(pattern); }
                    detail = $"collapsed {label}";
                    return true;
                }
                case UiaOperationKind.Scroll:
                {
                    if (!UiaActionPolicy.TryResolveScroll(operation, value, out var hAmount, out var vAmount))
                    {
                        detail = $"unknown scroll direction '{value ?? operation}'";
                        return false;
                    }
                    var pattern = TryGetPattern<IUIAutomationScrollPattern>(target, PatternScroll);
                    if (pattern == null) { detail = $"{label} does not support scroll"; return false; }
                    try
                    {
                        var hr = pattern.Scroll(hAmount, vAmount);
                        if (hr != 0) { detail = $"scroll failed on {label} (0x{hr:X8})"; return false; }
                    }
                    finally { Release(pattern); }
                    detail = $"scrolled {label}";
                    return true;
                }
                default:
                    detail = "unsupported uia operation";
                    return false;
            }
        }
        catch
        {
            detail = $"uia action failed on {label}";
            return false;
        }
        finally
        {
            Release(scope);
            Release(target);
            Release(uia);
            if (comInitialized) CoUninitialize();
        }
    }

    private static bool FindForTarget(
        IUIAutomation uia,
        IUIAutomationElement scopeRoot,
        UiaElementInfo? element,
        string? name,
        out IUIAutomationElement? found)
    {
        found = null;
        if (element != null && !string.IsNullOrWhiteSpace(element.AutomationId))
        {
            var controlType = ControlTypeForRole(element.Role);
            if (FindByAutomationId(uia, scopeRoot, element.AutomationId, controlType, out found))
            {
                return true;
            }
        }

        var label = element != null && !string.IsNullOrWhiteSpace(element.Name)
            ? element.Name
            : name ?? string.Empty;
        var variants = UiaMatch.NameVariants(label);
        if (variants.Length == 0) return false;
        return FindByNameNearest(uia, scopeRoot, variants, element, out found);
    }

    private static bool FindByAutomationId(
        IUIAutomation uia,
        IUIAutomationElement scopeRoot,
        string automationId,
        int controlType,
        out IUIAutomationElement? found)
    {
        found = null;
        IntPtr idCondition = IntPtr.Zero;
        IntPtr typeCondition = IntPtr.Zero;
        IntPtr combined = IntPtr.Zero;
        try
        {
            if (uia.CreatePropertyCondition(UiaAutomationIdPropertyId, automationId, out idCondition) != 0 ||
                idCondition == IntPtr.Zero)
            {
                return false;
            }

            if (controlType > 0)
            {
                if (uia.CreatePropertyCondition(UiaControlTypePropertyId, controlType, out typeCondition) != 0 ||
                    typeCondition == IntPtr.Zero ||
                    uia.CreateAndCondition(idCondition, typeCondition, out combined) != 0 ||
                    combined == IntPtr.Zero)
                {
                    return false;
                }
            }

            var condition = combined != IntPtr.Zero ? combined : idCondition;
            if (scopeRoot.FindFirst(TreeScopeDescendants, condition, out var hit) != 0 || hit == null)
            {
                return false;
            }
            if (ReadBool(hit, UiaIsOffscreenPropertyId) == true)
            {
                Release(hit);
                return false;
            }
            found = hit;
            return true;
        }
        finally
        {
            if (combined != IntPtr.Zero) Marshal.Release(combined);
            if (typeCondition != IntPtr.Zero) Marshal.Release(typeCondition);
            if (idCondition != IntPtr.Zero) Marshal.Release(idCondition);
        }
    }

    private static bool FindByNameNearest(
        IUIAutomation uia,
        IUIAutomationElement scopeRoot,
        string[] variants,
        UiaElementInfo? anchor,
        out IUIAutomationElement? found)
    {
        found = null;
        var hasAnchor = anchor != null && anchor.Width > 0 && anchor.Height > 0;
        var anchorX = hasAnchor ? anchor!.X + anchor.Width / 2 : 0;
        var anchorY = hasAnchor ? anchor.Y + anchor.Height / 2 : 0;
        var bestDistance = double.MaxValue;

        foreach (var variant in variants)
        {
            IntPtr nameCondition = IntPtr.Zero;
            try
            {
                if (uia.CreatePropertyCondition(UiaNamePropertyId, variant, out nameCondition) != 0 ||
                    nameCondition == IntPtr.Zero)
                {
                    continue;
                }

                foreach (var controlType in ClickableTypes)
                {
                    IntPtr typeCondition = IntPtr.Zero;
                    IntPtr combined = IntPtr.Zero;
                    try
                    {
                        if (uia.CreatePropertyCondition(UiaControlTypePropertyId, controlType, out typeCondition) != 0 ||
                            typeCondition == IntPtr.Zero ||
                            uia.CreateAndCondition(nameCondition, typeCondition, out combined) != 0 ||
                            combined == IntPtr.Zero)
                        {
                            continue;
                        }

                        if (scopeRoot.FindFirst(TreeScopeDescendants, combined, out var hit) != 0 || hit == null)
                        {
                            continue;
                        }
                        if (ReadBool(hit, UiaIsOffscreenPropertyId) == true)
                        {
                            Release(hit);
                            continue;
                        }
                        if (!hasAnchor)
                        {
                            found = hit;
                            return true;
                        }
                        if (TryReadRect(hit, out var left, out var top, out var width, out var height))
                        {
                            var cx = left + width / 2;
                            var cy = top + height / 2;
                            var distance = (double)(cx - anchorX) * (cx - anchorX) +
                                           (double)(cy - anchorY) * (cy - anchorY);
                            if (distance < bestDistance)
                            {
                                Release(found);
                                found = hit;
                                bestDistance = distance;
                                continue;
                            }
                        }
                        Release(hit);
                    }
                    finally
                    {
                        if (combined != IntPtr.Zero) Marshal.Release(combined);
                        if (typeCondition != IntPtr.Zero) Marshal.Release(typeCondition);
                    }
                }
            }
            finally
            {
                if (nameCondition != IntPtr.Zero) Marshal.Release(nameCondition);
            }
        }

        return found != null;
    }

    private static T? TryGetPattern<T>(IUIAutomationElement element, int patternId) where T : class
    {
        try
        {
            if (element.GetCurrentPattern(patternId, out var raw) != 0 || raw == IntPtr.Zero)
            {
                return null;
            }
            try
            {
                return Marshal.GetObjectForIUnknown(raw) as T;
            }
            finally
            {
                Marshal.Release(raw);
            }
        }
        catch
        {
            return null;
        }
    }

    private static int ControlTypeForRole(string? role) => (role ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "button" => 50000,
        "link" => 50005,
        "menu" => 50011,
        "tab" => 50019,
        "checkbox" => 50002,
        "radio" => 50013,
        "listitem" => 50007,
        "treeitem" => 50024,
        "splitbutton" => 50031,
        "combobox" => 50003,
        "edit" => 50004,
        _ => 0,
    };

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
