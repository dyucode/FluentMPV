using System.Runtime.InteropServices;

namespace WinUIMpvPlayer.Rendering;

/// <summary>
/// WinUI 3 native COM interop interface for Microsoft.UI.Xaml.Controls.SwapChainPanel.
/// Note: GUID differs from legacy UWP Windows.UI.Xaml ISwapChainPanelNative.
/// </summary>
[ComImport]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
[Guid("63aad0b8-7c24-40ff-85a8-640d944cc325")]
internal interface ISwapChainPanelNative
{
    [PreserveSig]
    int SetSwapChain([In] nint swapChain);
}
