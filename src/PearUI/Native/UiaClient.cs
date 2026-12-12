using System.Runtime.InteropServices;

namespace PearUI.Native;

/// <summary>
/// The few parts of Windows' UI Automation that reading another program's window needs. WPF has its own client, but that one also hooks
/// every window event on the PC as soon as something listens; this one only hears the window it was pointed at.
/// </summary>
internal static class UiaClient
{
    public const int NameProperty = 30005, AutomationIdProperty = 30011, ValueProperty = 30047;
    public const int ScopeElement = 1, ScopeDescendants = 4;

    public static IUIAutomation Create() => (IUIAutomation)new CUIAutomation();

    [ComImport, Guid("ff48dba4-60ef-4201-aa87-54103eef594e")] private class CUIAutomation { }

    // "_" methods are only there to keep the others in their place.
    [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IUIAutomation
    {
        void _CompareElements(); void _CompareRuntimeIds(); void _GetRootElement();
        IUIAutomationElement ElementFromHandle(IntPtr hwnd);
        void _ElementFromPoint(); void _GetFocusedElement(); void _GetRootElementBuildCache(); void _ElementFromHandleBuildCache();
        void _ElementFromPointBuildCache(); void _GetFocusedElementBuildCache(); void _CreateTreeWalker(); void _ControlViewWalker(); void _ContentViewWalker();
        IUIAutomationTreeWalker RawViewWalker();
        IUIAutomationCondition RawViewCondition();
        void _ControlViewCondition(); void _ContentViewCondition();
        IUIAutomationCacheRequest CreateCacheRequest();
        void _CreateTrueCondition(); void _CreateFalseCondition();
        IUIAutomationCondition CreatePropertyCondition(int property, object value);
        void _CreatePropertyConditionEx(); void _CreateAndCondition(); void _CreateAndConditionFromArray(); void _CreateAndConditionFromNativeArray();
        void _CreateOrCondition(); void _CreateOrConditionFromArray(); void _CreateOrConditionFromNativeArray(); void _CreateNotCondition();
        void _AddAutomationEventHandler(); void _RemoveAutomationEventHandler();
        void AddPropertyChangedEventHandlerNativeArray(IUIAutomationElement element, int scope, IUIAutomationCacheRequest cache, IPropertyChangedHandler handler,
            [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 5)] int[] properties, int count);
        void _AddPropertyChangedEventHandler();
        void RemovePropertyChangedEventHandler(IUIAutomationElement element, IPropertyChangedHandler handler);
        void AddStructureChangedEventHandler(IUIAutomationElement element, int scope, IUIAutomationCacheRequest cache, IStructureChangedHandler handler);
        void RemoveStructureChangedEventHandler(IUIAutomationElement element, IStructureChangedHandler handler);
    }

    [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IUIAutomationElement
    {
        void _SetFocus();
        [return: MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_I4)] int[] GetRuntimeId();
        void _FindFirst(); void _FindAll(); void _FindFirstBuildCache();
        IUIAutomationElementArray FindAllBuildCache(int scope, IUIAutomationCondition condition, IUIAutomationCacheRequest cache);
        void _BuildUpdatedCache(); void _GetCurrentPropertyValue(); void _GetCurrentPropertyValueEx();
        object GetCachedPropertyValue(int property);
        object GetCachedPropertyValueEx(int property, [MarshalAs(UnmanagedType.Bool)] bool ignoreDefault);
    }

    [ComImport, Guid("14314595-b4bc-4055-95f2-58f2e42c9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IUIAutomationElementArray
    {
        int Length();
        IUIAutomationElement GetElement(int index);
    }

    [ComImport, Guid("4042c624-389c-4afc-a630-9df854a541fc"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IUIAutomationTreeWalker
    {
        void _GetParentElement(); void _GetFirstChildElement(); void _GetLastChildElement(); void _GetNextSiblingElement(); void _GetPreviousSiblingElement(); void _NormalizeElement();
        IUIAutomationElement GetParentElementBuildCache(IUIAutomationElement element, IUIAutomationCacheRequest cache);
    }

    [ComImport, Guid("b32a92b5-bc25-4078-9c08-d7ee95c48e03"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IUIAutomationCacheRequest
    {
        void AddProperty(int property);
        void _AddPattern(); void _Clone(); void _GetTreeScope(); void _SetTreeScope(); void _GetTreeFilter();
        void SetTreeFilter(IUIAutomationCondition filter);
    }

    [ComImport, Guid("352ffba8-0973-437c-a61f-f64cafd81df9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IUIAutomationCondition { }

    [ComImport, Guid("40cd37d4-c756-4b0c-8c6f-bddfeeb13b50"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPropertyChangedHandler
    {
        void HandlePropertyChangedEvent(IUIAutomationElement sender, int property, object value);
    }

    [ComImport, Guid("e81d1b4e-11c5-42f8-9754-e7036c79f054"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IStructureChangedHandler
    {
        void HandleStructureChangedEvent(IUIAutomationElement sender, int change, [MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_I4)] int[] runtimeId);
    }
}
