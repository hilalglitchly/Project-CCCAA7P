using System.ComponentModel;
using System.Runtime.InteropServices;

namespace DchuProbe;

/// <summary>
/// Strictly read-only P/Invoke wrapper for Clevo's InsydeDCHU.dll (x64).
/// Write exports (SetDCHU_Data, SetDCHU_DataEx, WriteAppSettings) are intentionally omitted.
/// </summary>
internal sealed class NativeDchu : IDisposable
{
    public const string DefaultDllPath = @"C:\Program Files (x86)\ControlCenter\DCHU\InsydeDCHU.dll";
    public const int BufferSize = 256; // Verified from Clevo GetWMIPackage IL (new byte[256]).

    private const uint LoadLibrarySearchDllLoadDir = 0x00000100;
    private const uint LoadLibrarySearchDefaultDirs = 0x00001000;

    private static readonly string[] RequiredReadExports =
    [
        "GetDCHU_Data_Integer",
        "GetDCHU_Data_Buffer",
        "ReadAppSettings",
    ];

    private readonly nint _handle;
    private bool _disposed;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetDchuDataIntegerDelegate(int command, ref int data);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetDchuDataBufferDelegate(int command, ref byte buffer);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ReadAppSettingsDelegate(int page, int offset, int length, ref byte buffer);

    private readonly GetDchuDataIntegerDelegate _getInt;
    private readonly GetDchuDataBufferDelegate _getBuffer;
    private readonly ReadAppSettingsDelegate _readAppSettings;

    public string DllPath { get; }

    private NativeDchu(string dllPath, nint handle)
    {
        DllPath = dllPath;
        _handle = handle;
        _getInt = BindExport<GetDchuDataIntegerDelegate>("GetDCHU_Data_Integer");
        _getBuffer = BindExport<GetDchuDataBufferDelegate>("GetDCHU_Data_Buffer");
        _readAppSettings = BindExport<ReadAppSettingsDelegate>("ReadAppSettings");
    }

    public static NativeDchu Load(string dllPath)
    {
        if (!Environment.Is64BitProcess)
        {
            throw new PlatformNotSupportedException("DchuProbe must run as an x64 process to match InsydeDCHU.dll.");
        }

        string fullPath = Path.GetFullPath(dllPath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"InsydeDCHU.dll not found at '{fullPath}'.", fullPath);
        }

        // Load with DLL's own directory in the search path so sibling VC++ runtimes resolve cleanly.
        nint handle = LoadLibraryExW(fullPath, 0, LoadLibrarySearchDllLoadDir | LoadLibrarySearchDefaultDirs);
        if (handle == 0)
        {
            int err = Marshal.GetLastWin32Error();
            throw new Win32Exception(err, $"Failed to load '{fullPath}' (Win32 error {err}).");
        }

        try
        {
            return new NativeDchu(fullPath, handle);
        }
        catch
        {
            NativeLibrary.Free(handle);
            throw;
        }
    }

    public IReadOnlyDictionary<string, bool> CheckReadExports()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var result = new Dictionary<string, bool>(RequiredReadExports.Length);
        foreach (string name in RequiredReadExports)
        {
            result[name] = NativeLibrary.TryGetExport(_handle, name, out _);
        }
        return result;
    }

    public (int Status, int Data) GetInteger(int command)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int data = 0;
        int status = _getInt(command, ref data);
        return (status, data);
    }

    public (int Status, byte[] Buffer) GetBuffer(int command)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        byte[] buffer = new byte[BufferSize];
        int status = _getBuffer(command, ref buffer[0]);
        return (status, buffer);
    }

    public (int Status, byte[] Buffer) ReadAppSettings(int page, int offset, int length)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(page);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfLessThan(length, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, 4096);

        byte[] buffer = new byte[length];
        int status = _readAppSettings(page, offset, length, ref buffer[0]);
        return (status, buffer);
    }

    private T BindExport<T>(string exportName) where T : Delegate
    {
        if (!NativeLibrary.TryGetExport(_handle, exportName, out nint addr))
        {
            throw new EntryPointNotFoundException($"Export '{exportName}' not found in '{DllPath}'.");
        }
        return Marshal.GetDelegateForFunctionPointer<T>(addr);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_handle != 0)
        {
            NativeLibrary.Free(_handle);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint LoadLibraryExW(string lpLibFileName, nint hFile, uint dwFlags);
}
