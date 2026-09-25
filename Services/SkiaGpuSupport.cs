using System.Runtime.InteropServices;
using OpenTK;
using OpenTK.Graphics;

namespace KaneCode.Services;

/// <summary>Checks WGL support without opening a Direct3D/OpenGL interop device.</summary>
internal static class SkiaGpuSupport
{
    private static readonly string[] s_requiredFunctions =
    [
        "wglDXOpenDeviceNV", "wglDXCloseDeviceNV", "wglDXSetResourceShareHandleNV",
        "wglDXRegisterObjectNV", "wglDXUnregisterObjectNV", "wglDXObjectAccessNV",
        "wglDXLockObjectsNV", "wglDXUnlockObjectsNV"
    ];

    internal static bool IsAvailable(out string? reason)
    {
        reason = "OpenGL/Direct3D interop unavailable";
        if (!SkiaBackend.PreferNativeGpuBackend())
        {
            reason = "native graphics backend unavailable";
            return false;
        }

        IntPtr previousContext = wglGetCurrentContext();
        IntPtr previousDc = wglGetCurrentDC();
        try
        {
            // A hidden plain GL window is sufficient to query WGL capabilities.
            // Never use SKGLElement as a probe: its constructor invokes the
            // unsupported interop entry point before managed code can recover.
            using NativeWindow window = new(1, 1, "KaneCode graphics probe",
                GameWindowFlags.Default, GraphicsMode.Default, DisplayDevice.Default);
            using GraphicsContext context = new(GraphicsMode.Default, window.WindowInfo);
            context.MakeCurrent(window.WindowInfo);

            string? extensions = null;
            IntPtr getExtensions = wglGetProcAddress("wglGetExtensionsStringARB");
            if (IsValidAddress(getExtensions))
            {
                GetExtensionsArb query = Marshal.GetDelegateForFunctionPointer<GetExtensionsArb>(getExtensions);
                extensions = Marshal.PtrToStringAnsi(query(wglGetCurrentDC()));
            }
            else
            {
                getExtensions = wglGetProcAddress("wglGetExtensionsStringEXT");
                if (IsValidAddress(getExtensions))
                {
                    GetExtensionsExt query = Marshal.GetDelegateForFunctionPointer<GetExtensionsExt>(getExtensions);
                    extensions = Marshal.PtrToStringAnsi(query());
                }
            }

            if (!SupportsDxInterop(extensions, wglGetProcAddress))
            {
                return false;
            }

            reason = null;
            return true;
        }
        catch (Exception ex) when (ex is GraphicsContextException
            or GraphicsModeException or InvalidOperationException
            or PlatformNotSupportedException or System.ComponentModel.Win32Exception
            or DllNotFoundException or EntryPointNotFoundException or TypeInitializationException)
        {
            reason = $"graphics capability check failed: {ex.Message}";
            return false;
        }
        finally
        {
            wglMakeCurrent(previousDc, previousContext);
        }
    }

    internal static bool SupportsDxInterop(string? extensions, Func<string, IntPtr> getAddress)
    {
        // Exact tokens matter: interop2 alone does not advertise the base extension.
        if (extensions is null || !extensions.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Contains("WGL_NV_DX_interop", StringComparer.Ordinal))
        {
            return false;
        }

        return s_requiredFunctions.All(name => IsValidAddress(getAddress(name)));
    }

    // Some WGL implementations return sentinel values for unsupported functions.
    private static bool IsValidAddress(IntPtr address) =>
        address != IntPtr.Zero && address != new IntPtr(1) && address != new IntPtr(2)
        && address != new IntPtr(3) && address != new IntPtr(-1);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr GetExtensionsArb(IntPtr dc);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr GetExtensionsExt();

    [DllImport("opengl32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
    private static extern IntPtr wglGetProcAddress(string name);

    [DllImport("opengl32.dll", ExactSpelling = true)]
    private static extern IntPtr wglGetCurrentContext();

    [DllImport("opengl32.dll", ExactSpelling = true)]
    private static extern IntPtr wglGetCurrentDC();

    [DllImport("opengl32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool wglMakeCurrent(IntPtr dc, IntPtr context);
}
