using DesktopFences.Models;
using Microsoft.Win32;
using static DesktopFences.Interop.NativeMethods;

namespace DesktopFences.Core;

/// <summary>
/// Keeps the special "Desktop" fence (FenceData.Kind == "desktop") in sync with the real desktop:
/// the user's Desktop folder, the Public Desktop folder, and whichever virtual icons (This PC,
/// Recycle Bin, ...) the user has enabled in Windows. Nothing on disk is ever moved or deleted —
/// the fence only *references* the items, so "organising" them just changes where they are shown.
///
/// Each desktop item belongs to exactly one fence: items dragged into another fence are skipped
/// by the sync so they don't also reappear in the Desktop fence.
///
/// Changes are detected event-driven (FindFirstChangeNotification on a small background thread
/// that posts WM_DESKTOP_CHANGED to the overlay) — no polling, no render timers.
/// Local filesystem/registry only; zero network access.
/// </summary>
internal sealed class DesktopFenceService : IDisposable
{
    public const uint WM_DESKTOP_CHANGED = WM_USER + 3;

    private const string ShellType = "shell";
    private const string ShellPrefix = "shell:::";
    private const string HideIconsKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\NewStartPanel";

    // CLSID, shown by default when Windows has no HideDesktopIcons value for it.
    private static readonly (string Clsid, bool ShownByDefault)[] VirtualItems =
    [
        ("{20D04FE0-3AEA-1069-A2D8-08002B30309D}", false), // This PC
        ("{59031a47-3f72-44a7-89c5-5595fe6b30ee}", false), // User's files
        ("{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}", false), // Network
        ("{645FF040-5081-101B-9F08-00AA002F954E}", true),  // Recycle Bin
        ("{5399E694-6CE5-4D6C-8FCE-1D8870FDCBA0}", false), // Control Panel
    ];

    private readonly IntPtr _hwnd;
    private readonly AppConfig _config;
    private readonly Action _requestRedraw;
    private readonly Action _saveConfig;
    private Thread? _watcher;
    private IntPtr _stopEvent;

    private readonly record struct DesktopEntry(string Target, string Name, string Type);

    public DesktopFenceService(IntPtr hwnd, AppConfig config, Action requestRedraw, Action saveConfig)
    {
        _hwnd = hwnd;
        _config = config;
        _requestRedraw = requestRedraw;
        _saveConfig = saveConfig;
    }

    // ─── Fence lifecycle ───────────────────────────────────────────────

    /// <summary>Returns the Desktop fence, creating (and populating) it if it doesn't exist yet.</summary>
    public FenceData EnsureFence()
    {
        var existing = _config.DesktopFence;
        if (existing != null) return existing;

        int count = Enumerate()?.Count ?? 0;
        const int cols = 8;
        int rows = Math.Max(2, (count + cols - 1) / cols);
        int width = FenceData.IconPadding * 2 + cols * FenceData.IconCellWidth;
        int height = FenceData.TitleBarHeight + 4 + rows * FenceData.IconCellHeight + FenceData.IconPadding;

        int screenW = GetSystemMetrics(0);
        int screenH = GetSystemMetrics(1);
        height = Math.Min(height, Math.Max(200, screenH - 100));

        var fence = new FenceData
        {
            Title = "Desktop",
            Kind = FenceData.DesktopKind,
            Width = width,
            Height = height,
            ExpandedHeight = height,
            X = Math.Max(20, screenW - width - 40),
            Y = 50
        };
        _config.Fences.Add(fence);
        Sync();
        _saveConfig();
        _requestRedraw();
        return fence;
    }

    /// <summary>
    /// Reconciles the Desktop fence with the real desktop: drops items that no longer exist,
    /// adds new ones into the first free cell. Existing items keep their positions.
    /// Returns true if anything changed (config is saved and a redraw requested).
    /// </summary>
    public bool Sync()
    {
        var fence = _config.DesktopFence;
        if (fence == null) return false;

        // null = couldn't read the desktop; leave the fence alone rather than wipe the layout.
        var entries = Enumerate();
        if (entries == null) return false;

        var onDesktop = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in entries) onDesktop.Add(e.Target);

        var elsewhere = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var other in _config.Fences)
        {
            if (other.IsDesktop) continue;
            foreach (var sc in other.Shortcuts) elsewhere.Add(sc.Target);
        }

        bool changed = false;

        for (int i = fence.Shortcuts.Count - 1; i >= 0; i--)
        {
            var sc = fence.Shortcuts[i];
            if (onDesktop.Contains(sc.Target) && !elsewhere.Contains(sc.Target)) continue;

            if (sc.CachedIcon != IntPtr.Zero) DestroyIcon(sc.CachedIcon);
            fence.Shortcuts.RemoveAt(i);
            changed = true;
        }

        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sc in fence.Shortcuts) present.Add(sc.Target);

        foreach (var e in entries)
        {
            if (present.Contains(e.Target) || elsewhere.Contains(e.Target)) continue;

            fence.MaterializeGridCells();
            var (col, row) = fence.FindFirstFreeCell();
            var item = new ShortcutItem { Name = e.Name, Target = e.Target, Type = e.Type, Col = col, Row = row };
            InputHandler.LoadShortcutIcon(item);
            fence.Shortcuts.Add(item);
            present.Add(e.Target);
            changed = true;
        }

        if (changed)
        {
            _saveConfig();
            _requestRedraw();
        }
        return changed;
    }

    /// <summary>
    /// True if the shortcut is something that lives on the desktop (so it may be placed in the
    /// Desktop fence). Arbitrary user shortcuts must not be dropped there: the next sync would
    /// purge them because they don't exist on the desktop.
    /// </summary>
    public static bool IsDesktopItem(ShortcutItem sc)
    {
        if (sc.Type == ShellType) return true;
        var dir = Path.GetDirectoryName(sc.Target);
        if (string.IsNullOrEmpty(dir)) return false;
        foreach (var d in GetDesktopDirs())
        {
            if (string.Equals(d, dir, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    // ─── Renaming ──────────────────────────────────────────────────────

    /// <summary>
    /// True if the item is a real file/folder sitting directly in a desktop folder, i.e. one the user
    /// may rename. Shortcuts to anything else (notepad.exe, a folder elsewhere...) and virtual items
    /// (Recycle Bin, ...) are never renamed on disk.
    /// </summary>
    public static bool CanRename(ShortcutItem sc) =>
        (sc.Type == "file" || sc.Type == "folder") && IsDesktopItem(sc);

    /// <summary>Same condition as renaming: only real desktop files/folders may be deleted from the fence.</summary>
    public static bool CanDelete(ShortcutItem sc) => CanRename(sc);

    // Extensions Explorer never shows (so the user never types them); they're kept automatically.
    private static bool IsHiddenExtension(string ext) =>
        ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".url", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".pif", StringComparison.OrdinalIgnoreCase);

    /// <summary>The name to pre-fill in the rename box: the full file name, extension included.</summary>
    public static string GetEditableName(ShortcutItem sc)
    {
        string name = Path.GetFileName(sc.Target);
        if (string.IsNullOrEmpty(name)) return sc.Name;
        if (File.Exists(sc.Target))
        {
            string ext = Path.GetExtension(name);
            if (IsHiddenExtension(ext)) name = name[..^ext.Length];
        }
        return name;
    }

    /// <summary>
    /// Renames the real file/folder on the desktop and updates the item to point at it. The new name is
    /// the full file name as typed (extension included, so it can be changed); only the extensions
    /// Explorer hides (.lnk/.url/.pif) are kept automatically. Never overwrites: fails if the name is
    /// taken. Returns false, changing nothing, on any problem (invalid name, name taken, file in use...).
    /// </summary>
    public static bool TryRename(ShortcutItem sc, string newName)
    {
        if (!CanRename(sc)) return false;
        if (!RenameOnDisk(sc.Target, newName, out var newPath)) return false;

        bool isDir = Directory.Exists(newPath);
        sc.Target = newPath;
        sc.Name = isDir ? Path.GetFileName(newPath) : Path.GetFileNameWithoutExtension(newPath);
        return true;
    }

    /// <summary>
    /// Moves the real desktop file/folder to the Recycle Bin (recoverable). The caller confirms with the
    /// user first. Returns true if the item is gone afterwards.
    /// </summary>
    public static bool TryRecycle(IntPtr owner, ShortcutItem sc)
    {
        if (!CanDelete(sc)) return false;
        string path = sc.Target;
        if (!File.Exists(path) && !Directory.Exists(path)) return true; // already gone

        // pFrom must be double-null-terminated.
        IntPtr from = System.Runtime.InteropServices.Marshal.StringToHGlobalUni(path + "\0");
        try
        {
            var op = new SHFILEOPSTRUCTW
            {
                hwnd = owner,
                wFunc = FO_DELETE,
                pFrom = from,
                fFlags = (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION),
            };
            SHFileOperationW(ref op);
        }
        catch { }
        finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(from); }

        return !File.Exists(path) && !Directory.Exists(path);
    }

    internal static bool RenameOnDisk(string oldPath, string newName, out string newPath)
    {
        newPath = oldPath;
        try
        {
            newName = newName.Trim();
            if (newName.Length == 0 || newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                newName.EndsWith('.') || newName == "." || newName == "..")
                return false;

            bool isDir = Directory.Exists(oldPath);
            if (!isDir && !File.Exists(oldPath)) return false;

            string dir = Path.GetDirectoryName(oldPath)!;
            // The name is the full file name (extension included). Only extensions Explorer hides
            // (.lnk/.url/.pif) are re-attached so a shortcut can't be broken by omission.
            string ext = isDir ? "" : Path.GetExtension(oldPath);
            if (ext.Length > 0 && IsHiddenExtension(ext) &&
                !newName.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                newName += ext;

            string candidate = Path.Combine(dir, newName);
            if (string.Equals(candidate, oldPath, StringComparison.Ordinal)) return false; // unchanged

            bool caseOnly = string.Equals(candidate, oldPath, StringComparison.OrdinalIgnoreCase);
            if (!caseOnly && (File.Exists(candidate) || Directory.Exists(candidate))) return false;

            if (isDir)
            {
                if (caseOnly)
                {
                    // Directory.Move refuses a case-only change; hop through a temporary name.
                    string temp = oldPath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
                    Directory.Move(oldPath, temp);
                    Directory.Move(temp, candidate);
                }
                else
                {
                    Directory.Move(oldPath, candidate);
                }
            }
            else
            {
                File.Move(oldPath, candidate); // no overwrite: throws if it exists
            }

            newPath = candidate;
            return true;
        }
        catch
        {
            return false;
        }
    }

    // ─── Enumeration ───────────────────────────────────────────────────

    private static string[] GetDesktopDirs()
    {
        var dirs = new List<string>(2);
        foreach (var folder in new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.CommonDesktopDirectory })
        {
            try
            {
                var path = Environment.GetFolderPath(folder);
                if (!string.IsNullOrEmpty(path) && Directory.Exists(path) &&
                    !dirs.Contains(path, StringComparer.OrdinalIgnoreCase))
                    dirs.Add(path);
            }
            catch { }
        }
        return dirs.ToArray();
    }

    /// <summary>Lists desktop items in Explorer-like order, or null if the desktop can't be read.</summary>
    private static List<DesktopEntry>? Enumerate()
    {
        var dirs = GetDesktopDirs();
        if (dirs.Length == 0) return null;

        var virtualItems = new List<DesktopEntry>();
        foreach (var (clsid, shownByDefault) in VirtualItems)
        {
            if (!IsVirtualItemShown(clsid, shownByDefault)) continue;
            string target = ShellPrefix + clsid;
            var name = GetShellDisplayName(target);
            if (!string.IsNullOrEmpty(name))
                virtualItems.Add(new DesktopEntry(target, name, ShellType));
        }

        var folders = new List<DesktopEntry>();
        var files = new List<DesktopEntry>();
        try
        {
            foreach (var dir in dirs)
            {
                foreach (var info in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                {
                    // desktop.ini, Thumbs.db etc. are hidden+system; Explorer doesn't show them either.
                    if ((info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;

                    bool isDir = (info.Attributes & FileAttributes.Directory) != 0;
                    string name = isDir ? info.Name : Path.GetFileNameWithoutExtension(info.Name);
                    if (string.IsNullOrEmpty(name)) name = info.Name;

                    (isDir ? folders : files).Add(new DesktopEntry(info.FullName, name, isDir ? "folder" : "file"));
                }
            }
        }
        catch
        {
            return null;
        }

        folders.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        files.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

        var result = new List<DesktopEntry>(virtualItems.Count + folders.Count + files.Count);
        result.AddRange(virtualItems);
        result.AddRange(folders);
        result.AddRange(files);
        return result;
    }

    private static bool IsVirtualItemShown(string clsid, bool shownByDefault)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(HideIconsKey, writable: false);
            if (key?.GetValue(clsid) is int hidden) return hidden == 0;
        }
        catch { }
        return shownByDefault;
    }

    // ─── Virtual shell items (This PC, Recycle Bin, ...) ───────────────

    private static bool TryParsePidl(string target, out IntPtr pidl)
    {
        pidl = IntPtr.Zero;
        if (!target.StartsWith(ShellPrefix, StringComparison.Ordinal)) return false;
        // "shell:::{CLSID}" -> parsing name "::{CLSID}"
        return SHParseDisplayName(target[6..], IntPtr.Zero, out pidl, 0, out _) == 0 && pidl != IntPtr.Zero;
    }

    private static unsafe string? GetShellDisplayName(string target)
    {
        if (!TryParsePidl(target, out var pidl)) return null;
        try
        {
            var shfi = new SHFILEINFOW();
            int r = SHGetFileInfoPidl(pidl, 0, ref shfi,
                (uint)System.Runtime.InteropServices.Marshal.SizeOf<SHFILEINFOW>(),
                SHGFI_PIDL | SHGFI_DISPLAYNAME);
            return r != 0 ? new string(shfi.szDisplayName) : null;
        }
        finally
        {
            CoTaskMemFree(pidl);
        }
    }

    /// <summary>Loads the 48px icon for a virtual shell item ("shell:::{CLSID}"), or 0 on failure.</summary>
    public static IntPtr LoadShellItemIcon(string target)
    {
        if (!TryParsePidl(target, out var pidl)) return IntPtr.Zero;
        try
        {
            var shfi = new SHFILEINFOW();
            int r = SHGetFileInfoPidl(pidl, 0, ref shfi,
                (uint)System.Runtime.InteropServices.Marshal.SizeOf<SHFILEINFOW>(),
                SHGFI_PIDL | SHGFI_SYSICONINDEX);
            if (r == 0 || shfi.iIcon < 0) return IntPtr.Zero;

            var iid = IID_IImageList;
            if (SHGetImageList(SHIL_EXTRALARGE, ref iid, out IntPtr imageList) == 0 && imageList != IntPtr.Zero)
                return ImageList_GetIcon(imageList, shfi.iIcon, ILD_TRANSPARENT);
        }
        catch { }
        finally
        {
            CoTaskMemFree(pidl);
        }
        return IntPtr.Zero;
    }

    // ─── Change watcher ────────────────────────────────────────────────

    /// <summary>Starts the background thread that posts WM_DESKTOP_CHANGED when the desktop folders change.</summary>
    public void StartWatching()
    {
        if (_watcher != null) return;

        _stopEvent = CreateEventW(IntPtr.Zero, true, false, null);
        if (_stopEvent == IntPtr.Zero) return;

        var handles = new List<IntPtr>(2);
        foreach (var dir in GetDesktopDirs())
        {
            var h = FindFirstChangeNotificationW(dir, false,
                FILE_NOTIFY_CHANGE_FILE_NAME | FILE_NOTIFY_CHANGE_DIR_NAME);
            if (h != IntPtr.Zero && h != new IntPtr(-1)) handles.Add(h);
        }

        if (handles.Count == 0)
        {
            CloseHandle(_stopEvent);
            _stopEvent = IntPtr.Zero;
            return;
        }

        var hwnd = _hwnd;
        var stop = _stopEvent;
        var dirHandles = handles.ToArray();
        _watcher = new Thread(() => WatchLoop(hwnd, stop, dirHandles))
        {
            IsBackground = true,
            Name = "DesktopFenceWatcher"
        };
        _watcher.Start();
    }

    private static unsafe void WatchLoop(IntPtr hwnd, IntPtr stopEvent, IntPtr[] dirHandles)
    {
        int n = dirHandles.Length;
        IntPtr* all = stackalloc IntPtr[n + 1];
        for (int i = 0; i < n; i++) all[i] = dirHandles[i];
        all[n] = stopEvent;

        while (true)
        {
            uint r = WaitForMultipleObjects((uint)(n + 1), all, false, INFINITE);
            if (r >= WAIT_OBJECT_0 + (uint)n) break; // stop event signalled, or the wait failed

            Thread.Sleep(200); // coalesce bursts (copying many files, OneDrive sync, ...)

            // Re-arm BEFORE posting: a change landing after this point raises a fresh
            // notification, while earlier ones are covered by the scan the post triggers.
            FindNextChangeNotification(all[r]);
            PostMessageW(hwnd, WM_DESKTOP_CHANGED, IntPtr.Zero, IntPtr.Zero);
        }

        foreach (var h in dirHandles) FindCloseChangeNotification(h);
    }

    public void Dispose()
    {
        if (_watcher != null)
        {
            SetEvent(_stopEvent);
            _watcher.Join(1000);
            _watcher = null;
        }
        if (_stopEvent != IntPtr.Zero)
        {
            CloseHandle(_stopEvent);
            _stopEvent = IntPtr.Zero;
        }
    }
}
