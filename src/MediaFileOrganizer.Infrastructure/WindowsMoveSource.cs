using System.ComponentModel;
using System.Runtime.InteropServices;
using MediaFileOrganizer.Core;
using Microsoft.Win32.SafeHandles;

namespace MediaFileOrganizer.Infrastructure;

internal static class WindowsMoveSource
{
    private const uint GenericRead = 0x80000000;
    private const uint DeleteAccess = 0x00010000;
    private const uint OpenExisting = 3;
    private const uint OpenReparsePoint = 0x00200000;
    private const uint SequentialScan = 0x08000000;
    private const uint NormalAttributes = 0x80;
    private const int FileDispositionInfo = 4;
    private const int FileStreamInfo = 7;
    private const int FileAttributeTagInfo = 9;

    public static FileStream Open(string path)
    {
        if (!OperatingSystem.IsWindows()) throw new OrganizationException("Safe move is available on Windows only.");

        // DELETE access and no sharing keep verification and deletion tied to one exclusive file handle.
        SafeFileHandle handle = CreateFileW(path, GenericRead | DeleteAccess, 0, IntPtr.Zero, OpenExisting,
            OpenReparsePoint | SequentialScan | NormalAttributes, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new IOException("The source could not be opened exclusively for a move.", new Win32Exception(error));
        }

        bool transferred = false;
        try
        {
            ValidateAttributesAndStreams(handle);
            FileStream stream = new(handle, FileAccess.Read, 81920, isAsync: false);
            transferred = true;
            return stream;
        }
        finally
        {
            if (!transferred) handle.Dispose();
        }
    }

    public static void DeleteOnClose(SafeFileHandle handle)
    {
        int deleteFile = 1;
        if (!SetFileInformationByHandle(handle, FileDispositionInfo, ref deleteFile, sizeof(int)))
        {
            throw new IOException("The verified move could not remove its source.", new Win32Exception(Marshal.GetLastWin32Error()));
        }
    }

    private static void ValidateAttributesAndStreams(SafeFileHandle handle)
    {
        for (int size = 65536; size <= 1024 * 1024; size *= 2)
        {
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (!GetFileInformationByHandleEx(handle, FileAttributeTagInfo, buffer, 8))
                {
                    throw new IOException("Source attributes could not be checked.", new Win32Exception(Marshal.GetLastWin32Error()));
                }

                FileAttributes attributes = (FileAttributes)Marshal.ReadInt32(buffer);
                if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Encrypted | FileAttributes.ReadOnly | FileAttributes.Directory)) != 0)
                {
                    throw new OrganizationException("Move requires an ordinary writable, unencrypted file. Read-only files, directories, and reparse points are not moved.");
                }

                if (!GetFileInformationByHandleEx(handle, FileStreamInfo, buffer, (uint)size))
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error is 122 or 234) continue;
                    throw new IOException("Source streams could not be checked; move was refused.", new Win32Exception(error));
                }

                int position = 0;
                while (true)
                {
                    if (position > size - 24) throw new OrganizationException("Source stream information is invalid; move was refused.");
                    IntPtr entry = IntPtr.Add(buffer, position);
                    int next = Marshal.ReadInt32(entry);
                    int nameLength = Marshal.ReadInt32(entry, 4);
                    if (nameLength < 0 || nameLength % 2 != 0 || nameLength > size - position - 24)
                    {
                        throw new OrganizationException("Source stream information is invalid; move was refused.");
                    }

                    string? name = Marshal.PtrToStringUni(IntPtr.Add(entry, 24), nameLength / 2);
                    if (name != "::$DATA")
                    {
                        throw new OrganizationException("This file has additional data streams that copying would not preserve. Move was refused; the original was retained.");
                    }

                    if (next == 0) return;
                    if (next < 24 + nameLength || next > size - position)
                    {
                        throw new OrganizationException("Source stream information is invalid; move was refused.");
                    }

                    position += next;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        throw new OrganizationException("Source stream information exceeds the supported size; move was refused.");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle CreateFileW(string fileName, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int informationClass, IntPtr information, uint size);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass, ref int information, uint size);
}
