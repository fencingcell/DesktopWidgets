using System.Runtime.InteropServices;
using System.Text;
using DesktopWidgets.Core.Logging;

namespace DesktopWidgets.Win32.Graphics;

/// <summary>
/// Compiles HLSL pixel shaders (ps_3_0) in-memory at startup using the OS-bundled d3dcompiler_47.dll
/// so WPF ShaderEffect runs native GPU shaders without requiring fxc.exe at build time.
/// </summary>
public static unsafe class HlslShaderCompiler
{
    private const uint D3DCOMPILE_OPTIMIZATION_LEVEL3 = 1u << 15;

    [DllImport("d3dcompiler_47.dll", CallingConvention = CallingConvention.StdCall)]
    private static extern int D3DCompile(
        byte[] pSrcData,
        nuint SrcDataSize,
        [MarshalAs(UnmanagedType.LPStr)] string? pSourceName,
        IntPtr pDefines,
        IntPtr pInclude,
        [MarshalAs(UnmanagedType.LPStr)] string pEntrypoint,
        [MarshalAs(UnmanagedType.LPStr)] string pTarget,
        uint Flags1,
        uint Flags2,
        out IntPtr ppCode,
        out IntPtr ppErrorMsgs);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ReleaseDelegate(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate IntPtr GetBufferPointerDelegate(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate nuint GetBufferSizeDelegate(IntPtr self);

    public static byte[]? CompilePixelShader(string hlslSource, string entryPoint = "main", string profile = "ps_3_0")
    {
        try
        {
            var srcBytes = Encoding.ASCII.GetBytes(hlslSource);
            var hr = D3DCompile(
                srcBytes,
                (nuint)srcBytes.Length,
                "LiquidGlass.hlsl",
                IntPtr.Zero,
                IntPtr.Zero,
                entryPoint,
                profile,
                D3DCOMPILE_OPTIMIZATION_LEVEL3,
                0,
                out var codeBlob,
                out var errBlob);

            if (errBlob != IntPtr.Zero)
            {
                try
                {
                    var msg = ReadBlobText(errBlob);
                    if (!string.IsNullOrWhiteSpace(msg))
                    {
                        if (hr < 0) AppLogger.Error($"HLSL compile failed (0x{hr:X8}): {msg}");
                        else AppLogger.Warn($"HLSL compile warning: {msg}");
                    }
                }
                finally
                {
                    ReleaseCom(errBlob);
                }
            }

            if (hr < 0 || codeBlob == IntPtr.Zero)
            {
                if (codeBlob != IntPtr.Zero) ReleaseCom(codeBlob);
                return null;
            }

            try
            {
                var bytes = ReadBlobBytes(codeBlob);
                AppLogger.Info($"HLSL {profile} compiled successfully ({bytes.Length} bytes).");
                return bytes;
            }
            finally
            {
                ReleaseCom(codeBlob);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("HlslShaderCompiler exception", ex);
            return null;
        }
    }

    private static byte[] ReadBlobBytes(IntPtr blob)
    {
        var vtable = *(IntPtr**)blob;
        var getPtr = Marshal.GetDelegateForFunctionPointer<GetBufferPointerDelegate>(vtable[3]);
        var getSize = Marshal.GetDelegateForFunctionPointer<GetBufferSizeDelegate>(vtable[4]);

        var ptr = getPtr(blob);
        var size = checked((int)getSize(blob));
        var output = new byte[size];
        if (size > 0 && ptr != IntPtr.Zero)
        {
            Marshal.Copy(ptr, output, 0, size);
        }
        return output;
    }

    private static string ReadBlobText(IntPtr blob)
    {
        var bytes = ReadBlobBytes(blob);
        return Encoding.UTF8.GetString(bytes).TrimEnd('\0').Trim();
    }

    private static void ReleaseCom(IntPtr comPtr)
    {
        if (comPtr == IntPtr.Zero) return;
        var vtable = *(IntPtr**)comPtr;
        var release = Marshal.GetDelegateForFunctionPointer<ReleaseDelegate>(vtable[2]);
        release(comPtr);
    }
}
