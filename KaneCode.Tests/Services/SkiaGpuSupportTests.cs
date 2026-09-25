using KaneCode.Services;

namespace KaneCode.Tests.Services;

public sealed class SkiaGpuSupportTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("WGL_ARB_extensions_string WGL_ARB_pixel_format")]
    [InlineData("WGL_NV_DX_interop2")]
    [InlineData("WGL_NV_DX_interop_suffix")]
    public void MissingInteropExtensionRejectsGpuWithoutLookingUpFunctions(string? extensions)
    {
        Assert.False(SkiaGpuSupport.SupportsDxInterop(extensions,
            _ => throw new InvalidOperationException("Must not query interop functions.")));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(-1)]
    public void InvalidOpenDeviceEntryPointRejectsGpu(long address)
    {
        Assert.False(SkiaGpuSupport.SupportsDxInterop("WGL_NV_DX_interop",
            name => name == "wglDXOpenDeviceNV" ? new IntPtr(address) : new IntPtr(4096)));
    }

    [Theory]
    [InlineData("wglDXCloseDeviceNV")]
    [InlineData("wglDXSetResourceShareHandleNV")]
    [InlineData("wglDXRegisterObjectNV")]
    [InlineData("wglDXUnregisterObjectNV")]
    [InlineData("wglDXObjectAccessNV")]
    [InlineData("wglDXLockObjectsNV")]
    [InlineData("wglDXUnlockObjectsNV")]
    public void IncompleteInteropImplementationRejectsGpu(string missingFunction)
    {
        Assert.False(SkiaGpuSupport.SupportsDxInterop("WGL_NV_DX_interop",
            name => name == missingFunction ? IntPtr.Zero : new IntPtr(4096)));
    }

    [Fact]
    public void CompleteInteropImplementationAllowsGpu()
    {
        Assert.True(SkiaGpuSupport.SupportsDxInterop(
            "WGL_ARB_extensions_string  WGL_NV_DX_interop WGL_NV_DX_interop2 ",
            _ => new IntPtr(4096)));
    }
}
