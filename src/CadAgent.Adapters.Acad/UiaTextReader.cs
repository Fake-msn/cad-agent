using System.Runtime.InteropServices;

namespace CadAgent.Adapters.Acad;

/// <summary>
/// <b>C 真机补读（2027-01-02）</b>：UI Automation COM 最小互操作（只读弹框正文文本，不引入 WPF/WindowsDesktop 依赖）。
/// <para>背景：AutoCAD 2017「安全性 - 未签名的可执行文件」弹框的正文（名称/发布者/位置…）位于
/// DirectUIHWND，<c>EnumChildWindows + GetWindowTextW</c> 读不到（只有按钮文本）；MSAA
/// （AccessibleObjectFromWindow）实测 childCount=1 读不到；UI Automation 能读到 ControlType.Text 的 Name
/// （真机取证：uia-probe.txt / c4-dialog-children.txt）。</para>
/// <para>仅声明所用 vtable 槽：IUIAutomation 的 ElementFromHandle(4)/CreateTrueCondition(19)、
/// IUIAutomationElement 的 FindAll(4)/get_CurrentControlType(19)/get_CurrentName(21)；其余槽位按头文件顺序
/// 占位声明（不调用）。任何失败/非 Windows → 返回空表（fail-closed，不改变弹框判定）。</para>
/// </summary>
internal static class UiaTextReader
{
    private const int UiaTextControlTypeId = 50020;
    private const int UiaDocumentControlTypeId = 50030;
    private const int TreeScopeDescendants = 4;

    [ComImport, Guid("30CBE57D-D9D0-452A-AB13-7AC5AC4825EE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomation
    {
        // 1..18 占位槽（按 UIAutomationClient.h 顺序；不调用）
        [PreserveSig] int CompareElements();
        [PreserveSig] int CompareRuntimeIds();
        [PreserveSig] int GetRootElement(out IntPtr root);
        [PreserveSig] int ElementFromHandle(IntPtr hwnd, out IUIAutomationElement element);
        [PreserveSig] int ElementFromPoint();
        [PreserveSig] int GetFocusedElement();
        [PreserveSig] int GetRootElementBuildCache();
        [PreserveSig] int ElementFromHandleBuildCache();
        [PreserveSig] int ElementFromPointBuildCache();
        [PreserveSig] int GetFocusedElementBuildCache();
        [PreserveSig] int CreateTreeWalker();
        [PreserveSig] int get_ControlViewWalker();
        [PreserveSig] int get_ContentViewWalker();
        [PreserveSig] int get_RawViewWalker();
        [PreserveSig] int get_RawViewCondition();
        [PreserveSig] int get_ControlViewCondition();
        [PreserveSig] int get_ContentViewCondition();
        [PreserveSig] int CreateCacheRequest();
        // 19
        [PreserveSig] int CreateTrueCondition(out IUIAutomationCondition condition);
    }

    [ComImport, Guid("352FFBA8-0973-437C-A61F-F64CAFD81DF9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationCondition { }

    [ComImport, Guid("D22108AA-8AC5-49A5-837B-37BBB3D7591E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElement
    {
        // 1..3
        [PreserveSig] int SetFocus();
        [PreserveSig] int GetRuntimeId();
        [PreserveSig] int FindFirst();
        // 4
        [PreserveSig] int FindAll(int scope, IUIAutomationCondition condition, out IUIAutomationElementArray found);
        // 5..18 占位槽
        [PreserveSig] int FindFirstBuildCache();
        [PreserveSig] int FindAllBuildCache();
        [PreserveSig] int BuildUpdatedCache();
        [PreserveSig] int GetCurrentPropertyValue();
        [PreserveSig] int GetCurrentPropertyValueEx();
        [PreserveSig] int GetCachedPropertyValue();
        [PreserveSig] int GetCachedPropertyValueEx();
        [PreserveSig] int GetCurrentPatternAs();
        [PreserveSig] int GetCachedPatternAs();
        [PreserveSig] int GetCurrentPattern();
        [PreserveSig] int GetCachedPattern();
        [PreserveSig] int GetCachedParent();
        [PreserveSig] int GetCachedChildren();
        [PreserveSig] int get_CurrentProcessId();
        // 19
        [PreserveSig] int get_CurrentControlType(out int controlType);
        // 20
        [PreserveSig] int get_CurrentLocalizedControlType();
        // 21
        [PreserveSig] int get_CurrentName([MarshalAs(UnmanagedType.BStr)] out string name);
    }

    [ComImport, Guid("14314595-B4BC-4055-95F2-58F2E42C9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElementArray
    {
        [PreserveSig] int get_Length(out int length);
        [PreserveSig] int GetElement(int index, out IUIAutomationElement element);
    }

    /// <summary>读取窗口（含 DirectUIHWND 内）所有 Text/Document 控件的 UIA Name；任何失败→空表。</summary>
    internal static IReadOnlyList<string> ReadTexts(IntPtr hwnd)
    {
        object? com = null;
        try
        {
            Type? type = Type.GetTypeFromCLSID(new Guid("ff48dba4-60ef-4201-aa87-54103eef594e"));
            if (type == null) return Array.Empty<string>();
            com = Activator.CreateInstance(type);
            if (com is not IUIAutomation uia) return Array.Empty<string>();
            if (uia.ElementFromHandle(hwnd, out IUIAutomationElement? root) != 0 || root == null)
                return Array.Empty<string>();
            if (uia.CreateTrueCondition(out IUIAutomationCondition? cond) != 0 || cond == null)
                return Array.Empty<string>();
            if (root.FindAll(TreeScopeDescendants, cond, out IUIAutomationElementArray? arr) != 0 || arr == null)
                return Array.Empty<string>();
            if (arr.get_Length(out int n) != 0 || n <= 0) return Array.Empty<string>();

            var texts = new List<string>();
            for (int i = 0; i < n; i++)
            {
                if (arr.GetElement(i, out IUIAutomationElement? el) != 0 || el == null) continue;
                try
                {
                    if (el.get_CurrentControlType(out int ct) != 0) continue;
                    if (ct != UiaTextControlTypeId && ct != UiaDocumentControlTypeId) continue;
                    if (el.get_CurrentName(out string? name) != 0) continue;
                    if (!string.IsNullOrWhiteSpace(name)) texts.Add(name!);
                }
                catch { /* 单元素不可读（已销毁/忙）→ 跳过 */ }
            }
            return texts;
        }
        catch { return Array.Empty<string>(); }
        finally
        {
            if (com != null && Marshal.IsComObject(com))
            {
                try { Marshal.ReleaseComObject(com); } catch { /* best-effort */ }
            }
        }
    }
}
