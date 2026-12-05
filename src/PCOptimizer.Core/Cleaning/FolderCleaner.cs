using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using PCOptimizer.Core.Interop;
using static PCOptimizer.Core.Interop.Native;

namespace PCOptimizer.Core.Cleaning;

public sealed record CleanResult(long BytesFreed, int FilesDeleted, int Failures)
{
    public static CleanResult operator +(CleanResult a, CleanResult b) =>
        new(a.BytesFreed + b.BytesFreed, a.FilesDeleted + b.FilesDeleted, a.Failures + b.Failures);

    public static readonly CleanResult Empty = new(0, 0, 0);
}

/// <summary>
/// Measures and empties folders without ever following reparse points (junctions, symlinks).
/// This matters because the elevated broker cleans folders such as C:\Windows\Temp that
/// standard users can write to: following a planted junction would let them delete files
/// anywhere on the disk.
///
/// Swap protection: every directory on the way down is opened with a handle that does not
/// share delete access, so nobody can rename or replace it with a junction while we work
/// inside it. Each child is opened with FILE_FLAG_OPEN_REPARSE_POINT and its type is checked
/// on the open handle, so a child swapped for a link after enumeration is removed as a link
/// and never followed. Deletion happens through the handle we checked.
/// </summary>
public static unsafe class FolderCleaner
{
    private const int MaxDepth = 256;
    private const uint FileAttributeDirectory = 0x10;
    private const uint FileAttributeReparsePoint = 0x400;

    public static long MeasureBytes(string root) => Walk(root, delete: false).BytesFreed;

    /// <summary>Deletes the contents of <paramref name="root"/>, keeping the folder itself.</summary>
    public static CleanResult EmptyFolder(string root) => Walk(root, delete: true);

    private static CleanResult Walk(string root, bool delete)
    {
        string full = Path.GetFullPath(root);
        using var dir = OpenDirectory(full, delete: false);
        if (dir is null) return CleanResult.Empty;
        return Process(dir, full, delete, depth: 0);
    }

    private static CleanResult Process(SafeFileHandle dir, string dirPath, bool delete, int depth)
    {
        if (depth > MaxDepth) return new CleanResult(0, 0, 1);

        long bytes = 0;
        int files = 0, failures = 0;

        List<DirEntry> entries;
        try { entries = Enumerate(dir); }
        catch (IOException) { return new CleanResult(0, 0, 1); }

        foreach (var entry in entries)
        {
            string childPath = Path.Combine(dirPath, entry.Name);
            bool isLink = (entry.Attributes & FileAttributeReparsePoint) != 0;
            bool isDir = (entry.Attributes & FileAttributeDirectory) != 0;

            if (isLink)
            {
                // Never follow. When cleaning, remove the link itself, not its target.
                if (delete && !DeleteEntry(childPath, isDir, out _)) failures++;
                continue;
            }

            if (isDir)
            {
                using var child = OpenDirectory(childPath, delete);
                if (child is null)
                {
                    // Either it vanished, is locked, or became a link after enumeration.
                    if (delete && IsLinkNow(childPath) && !DeleteEntry(childPath, true, out _)) failures++;
                    else if (delete) failures++;
                    continue;
                }

                var inner = Process(child, childPath, delete, depth + 1);
                bytes += inner.BytesFreed;
                files += inner.FilesDeleted;
                failures += inner.Failures;
                if (delete && inner.Failures == 0 && !MarkForDeletion(child)) failures++;
                continue;
            }

            if (!delete)
            {
                bytes += entry.Size;
                continue;
            }

            if (DeleteEntry(childPath, isDir: false, out long size))
            {
                bytes += size;
                files++;
            }
            else failures++; // usually a file in use; skip it
        }

        return new CleanResult(bytes, files, failures);
    }

    /// <summary>
    /// Opens a real (non-reparse) directory. Share mode excludes delete, which stops anyone
    /// else renaming or deleting it while we hold the handle.
    /// </summary>
    private static SafeFileHandle? OpenDirectory(string path, bool delete)
    {
        uint access = FILE_LIST_DIRECTORY | FILE_READ_ATTRIBUTES | SYNCHRONIZE | (delete ? DELETE : 0);
        var handle = CreateFile(LongPath(path), access, FILE_SHARE_READ | FILE_SHARE_WRITE, 0, OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, 0);
        if (handle.IsInvalid) { handle.Dispose(); return null; }

        FILE_ATTRIBUTE_TAG_INFO tag;
        if (!GetFileInformationByHandleEx(handle, FileAttributeTagInfo, &tag, (uint)sizeof(FILE_ATTRIBUTE_TAG_INFO))
            || (tag.FileAttributes & FileAttributeReparsePoint) != 0
            || (tag.FileAttributes & FileAttributeDirectory) == 0)
        {
            handle.Dispose();
            return null;
        }
        return handle;
    }

    private static bool IsLinkNow(string path)
    {
        try { return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Opens the entry itself (never a link target) and deletes it through that handle.</summary>
    private static bool DeleteEntry(string path, bool isDir, out long size)
    {
        size = 0;
        uint flags = FILE_FLAG_OPEN_REPARSE_POINT | (isDir ? FILE_FLAG_BACKUP_SEMANTICS : 0);
        string longPath = LongPath(path);
        var handle = CreateFile(longPath, DELETE | FILE_READ_ATTRIBUTES | FILE_WRITE_ATTRIBUTES | SYNCHRONIZE,
            FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, 0, OPEN_EXISTING, flags, 0);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            handle = CreateFile(longPath, DELETE | FILE_READ_ATTRIBUTES | SYNCHRONIZE,
                FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, 0, OPEN_EXISTING, flags, 0);
            if (handle.IsInvalid) { handle.Dispose(); return false; }
        }

        using (handle)
        {
            FILE_STANDARD_INFO info;
            if (GetFileInformationByHandleEx(handle, FileStandardInfo, &info, (uint)sizeof(FILE_STANDARD_INFO)))
                size = info.EndOfFile;

            return MarkForDeletion(handle);
        }
    }

    private static bool MarkForDeletion(SafeFileHandle handle)
    {
        uint ex = FILE_DISPOSITION_FLAG_DELETE | FILE_DISPOSITION_FLAG_POSIX_SEMANTICS | FILE_DISPOSITION_FLAG_IGNORE_READONLY_ATTRIBUTE;
        if (SetFileInformationByHandle(handle, FileDispositionInfoEx, &ex, sizeof(uint))) return true;

        // If FileDispositionInfoEx failed (e.g. FAT32, filter drivers, or read-only attribute),
        // clear FILE_ATTRIBUTE_READONLY directly on the open handle (still TOCTOU-safe) and retry.
        ClearReadOnly(handle);
        if (SetFileInformationByHandle(handle, FileDispositionInfoEx, &ex, sizeof(uint))) return true;

        // Fallback for file systems without FileDispositionInfoEx: classic delete-on-close.
        byte deleteFile = 1;
        return SetFileInformationByHandle(handle, FileDispositionInfo, &deleteFile, 1);
    }

    private static void ClearReadOnly(SafeFileHandle handle)
    {
        FILE_BASIC_INFO basic;
        if (!GetFileInformationByHandleEx(handle, FileBasicInfo, &basic, (uint)sizeof(FILE_BASIC_INFO))) return;
        if ((basic.FileAttributes & FILE_ATTRIBUTE_READONLY) == 0) return;

        uint cleared = basic.FileAttributes & ~FILE_ATTRIBUTE_READONLY;
        var update = new FILE_BASIC_INFO { FileAttributes = cleared == 0 ? FILE_ATTRIBUTE_NORMAL : cleared };
        SetFileInformationByHandle(handle, FileBasicInfo, &update, (uint)sizeof(FILE_BASIC_INFO));
    }

    private readonly record struct DirEntry(string Name, uint Attributes, long Size);

    /// <summary>Lists a directory through its open handle (FILE_FULL_DIR_INFO records).</summary>
    private static List<DirEntry> Enumerate(SafeFileHandle dir)
    {
        var result = new List<DirEntry>();
        const int bufferSize = 64 * 1024;
        byte* buffer = (byte*)NativeMemory.AlignedAlloc(bufferSize, 8);
        try
        {
            int infoClass = FileFullDirectoryRestartInfo;
            while (true)
            {
                if (!GetFileInformationByHandleEx(dir, infoClass, buffer, bufferSize))
                {
                    int error = Marshal.GetLastPInvokeError();
                    if (error == ERROR_NO_MORE_FILES) break;
                    throw new IOException($"Directory listing failed ({error}).");
                }
                infoClass = FileFullDirectoryInfo;

                byte* p = buffer;
                while (true)
                {
                    uint next = *(uint*)p;
                    long endOfFile = *(long*)(p + 40);
                    uint attributes = *(uint*)(p + 56);
                    uint nameBytes = *(uint*)(p + 60);
                    string name = new((char*)(p + 68), 0, (int)(nameBytes / 2));
                    if (name is not "." and not "..") result.Add(new DirEntry(name, attributes, endOfFile));
                    if (next == 0) break;
                    p += next;
                }
            }
        }
        finally { NativeMemory.AlignedFree(buffer); }
        return result;
    }

    private static string LongPath(string path) =>
        path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path
        : path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..]
        : @"\\?\" + path;
}

/// <summary>Moves files and folders to the Recycle Bin so the user can restore them.</summary>
public static unsafe class RecycleBin
{
    /// <returns>True if Windows reports success and nothing was aborted.</returns>
    public static bool Send(IReadOnlyCollection<string> paths)
    {
        if (paths.Count == 0) return true;
        // Double-null-terminated list of full paths.
        string list = string.Join('\0', paths.Select(Path.GetFullPath)) + "\0\0";
        fixed (char* from = list)
        {
            var op = new SHFILEOPSTRUCTW
            {
                wFunc = FO_DELETE,
                pFrom = (nint)from,
                // WANTNUKEWARNING: if an item is too big for the bin, Windows asks before deleting it permanently.
                fFlags = (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI | FOF_WANTNUKEWARNING),
            };
            int rc = SHFileOperationW(&op);
            return rc == 0 && op.fAnyOperationsAborted == 0;
        }
    }

    public static (long Bytes, long Items) Query()
    {
        var info = new SHQUERYRBINFO { cbSize = (uint)sizeof(SHQUERYRBINFO) };
        return SHQueryRecycleBinW(null, &info) == 0 ? (info.i64Size, info.i64NumItems) : (0, 0);
    }

    public static bool Empty() => SHEmptyRecycleBinW(0, null, SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND) is 0 or unchecked((int)0x8000FFFF);
}
