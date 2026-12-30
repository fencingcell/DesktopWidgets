using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Search;

namespace DesktopWidgets.Win32.Search;

/// <summary>
/// Lazily scans launchable Windows apps from Start Menu, Desktop shortcuts,
/// and native Shell FOLDERID_AppsFolder (UWP / Microsoft Store apps) with zero UAC
/// and zero PowerShell subprocesses.
/// </summary>
public sealed class WindowsAppCatalogProvider
{
    private static readonly Guid FolderIdAppsFolder = new("1E87508D-89C2-42F0-8A7E-645A0F50CA58");
    private static readonly Guid BhidEnumItems = new("94F60519-2850-4924-AA5A-D15E84868039");
    private static readonly PROPERTYKEY PkeyAppUserModelId = new(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);
    private static readonly PROPERTYKEY PkeyLinkTargetPath = new(new Guid("B9B4B3FC-2B51-4A42-B5D8-324146AFCF25"), 2);

    private static readonly string[] NoiseTokens =
    [
        "uninstall", "卸载", "readme", "自述", "manual", "license",
        "documentation", "release notes", "website", "官方网站", "help", "帮助文档"
    ];

    public Task<IReadOnlyList<AppIndexEntry>> ScanAsync(CancellationToken ct = default)
    {
        var tcs = new TaskCompletionSource<IReadOnlyList<AppIndexEntry>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                var list = ScanOnStaThread(ct);
                tcs.TrySetResult(list);
            }
            catch (OperationCanceledException oce)
            {
                tcs.TrySetCanceled(oce.CancellationToken);
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"WindowsAppCatalogProvider scan failed: {ex.Message}");
                tcs.TrySetResult([]);
            }
        })
        {
            Name = "DesktopWidgets.AppCatalogScan",
            IsBackground = true
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    public static bool TryLaunchApp(AppIndexEntry entry, out string? error)
    {
        error = null;
        try
        {
            if (entry.LaunchKind == AppLaunchKind.UwpAppUserModelId)
            {
                if (!SearchQueryRouter.IsValidAppUserModelId(entry.LaunchTarget))
                {
                    error = "Invalid AppUserModelId.";
                    return false;
                }

                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"shell:AppsFolder\\{entry.LaunchTarget}",
                    UseShellExecute = true
                });
                return true;
            }

            if (string.IsNullOrWhiteSpace(entry.LaunchTarget))
            {
                error = "Empty launch target.";
                return false;
            }

            var psi = new ProcessStartInfo
            {
                FileName = entry.LaunchTarget,
                UseShellExecute = true
            };
            if (!string.IsNullOrWhiteSpace(entry.WorkingDirectory) && Directory.Exists(entry.WorkingDirectory))
            {
                psi.WorkingDirectory = entry.WorkingDirectory;
            }

            Process.Start(psi);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            AppLogger.Warn($"Failed to launch app '{entry.DisplayName}': {ex.Message}");
            return false;
        }
    }

    public static bool TryOpenUrl(string url, out string? error)
    {
        error = null;
        if (!SearchQueryRouter.TryBuildSafeWebUrl(url, out var safeUrl))
        {
            error = "Rejected non-http(s) URL.";
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = safeUrl,
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            AppLogger.Warn($"Failed to open web URL: {ex.Message}");
            return false;
        }
    }

    private static IReadOnlyList<AppIndexEntry> ScanOnStaThread(CancellationToken ct)
    {
        var results = new List<AppIndexEntry>(160);
        var seenDedupKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Native Shell FOLDERID_AppsFolder (covers Store/UWP apps and registered Win32 Start apps)
        EnumerateAppsFolder(results, seenDedupKeys, ct);

        // 2. Start Menu + Desktop shortcuts (.lnk) for custom / portable apps not in AppsFolder
        var folders = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
        };

        foreach (var folder in folders)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) continue;
            var isDesktop = folder.EndsWith("Desktop", StringComparison.OrdinalIgnoreCase);
            ScanShortcutDirectory(folder, recurse: !isDesktop, results, seenDedupKeys, ct);
        }

        return results;
    }

    private static void EnumerateAppsFolder(
        List<AppIndexEntry> results,
        HashSet<string> seenDedupKeys,
        CancellationToken ct)
    {
        IShellItem? appsFolder = null;
        IEnumShellItems? enumerator = null;
        try
        {
            var folderId = FolderIdAppsFolder;
            var shellItemIid = typeof(IShellItem).GUID;
            var hr = SHGetKnownFolderItem(ref folderId, 0, IntPtr.Zero, ref shellItemIid, out var folderObj);
            if (hr != 0 || folderObj is not IShellItem folderItem) return;
            appsFolder = folderItem;

            var bhid = BhidEnumItems;
            var enumIid = typeof(IEnumShellItems).GUID;
            if (appsFolder.BindToHandler(IntPtr.Zero, ref bhid, ref enumIid, out var enumObj) != 0 ||
                enumObj is not IEnumShellItems shellEnum)
            {
                return;
            }
            enumerator = shellEnum;

            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var nextHr = enumerator.Next(1, out var item, out var fetched);
                if (nextHr != 0 || fetched == 0 || item is null) break;

                try
                {
                    if (item.GetDisplayName(SIGDN.NORMALDISPLAY, out var displayName) != 0 ||
                        string.IsNullOrWhiteSpace(displayName))
                    {
                        continue;
                    }

                    displayName = displayName.Trim();
                    if (IsNoiseEntry(displayName)) continue;

                    string? aumid = null;
                    string? linkTarget = null;
                    if (item is IShellItem2 item2)
                    {
                        var pkAumid = PkeyAppUserModelId;
                        if (item2.GetString(ref pkAumid, out var rawAumid) == 0 && !string.IsNullOrWhiteSpace(rawAumid))
                        {
                            aumid = rawAumid.Trim();
                        }

                        var pkTarget = PkeyLinkTargetPath;
                        if (item2.GetString(ref pkTarget, out var rawTarget) == 0 && !string.IsNullOrWhiteSpace(rawTarget))
                        {
                            linkTarget = rawTarget.Trim();
                        }
                    }

                    if (string.IsNullOrWhiteSpace(aumid) || !SearchQueryRouter.IsValidAppUserModelId(aumid))
                    {
                        continue;
                    }

                    var dedupKey = BuildDedupKey(displayName, linkTarget, aumid);
                    if (!seenDedupKeys.Add(dedupKey)) continue;
                    seenDedupKeys.Add("name:" + displayName);
                    if (!string.IsNullOrWhiteSpace(linkTarget))
                    {
                        seenDedupKeys.Add("target:" + linkTarget);
                    }

                    var alias = ExtractAlias(linkTarget, aumid);
                    results.Add(new AppIndexEntry(
                        AppKey: "uwp:" + aumid,
                        DisplayName: displayName,
                        LaunchTarget: aumid,
                        LaunchKind: AppLaunchKind.UwpAppUserModelId,
                        WorkingDirectory: null,
                        ExecutableAlias: alias,
                        Subtitle: null,
                        IconSourcePath: $"shell:AppsFolder\\{aumid}"));
                }
                finally
                {
                    Marshal.ReleaseComObject(item);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLogger.Warn($"AppsFolder enumeration skipped: {ex.Message}");
        }
        finally
        {
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
            if (appsFolder is not null) Marshal.ReleaseComObject(appsFolder);
        }
    }

    private static void ScanShortcutDirectory(
        string rootDir,
        bool recurse,
        List<AppIndexEntry> results,
        HashSet<string> seenDedupKeys,
        CancellationToken ct)
    {
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(
                rootDir,
                "*.lnk",
                new EnumerationOptions
                {
                    IgnoreInaccessible = true,
                    RecurseSubdirectories = recurse,
                    MaxRecursionDepth = recurse ? 4 : 0
                });
        }
        catch
        {
            return;
        }

        foreach (var lnkPath in files)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var displayName = Path.GetFileNameWithoutExtension(lnkPath).Trim();
                if (string.IsNullOrWhiteSpace(displayName) || IsNoiseEntry(displayName)) continue;

                var (targetPath, workDir) = ResolveShortcut(lnkPath);
                if (!string.IsNullOrWhiteSpace(targetPath))
                {
                    var ext = Path.GetExtension(targetPath);
                    if (ext.Equals(".chm", StringComparison.OrdinalIgnoreCase) ||
                        ext.Equals(".txt", StringComparison.OrdinalIgnoreCase) ||
                        ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase) ||
                        ext.Equals(".html", StringComparison.OrdinalIgnoreCase) ||
                        ext.Equals(".htm", StringComparison.OrdinalIgnoreCase) ||
                        ext.Equals(".url", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (IsNoiseEntry(Path.GetFileNameWithoutExtension(targetPath)))
                    {
                        continue;
                    }
                }

                if (seenDedupKeys.Contains("name:" + displayName)) continue;
                if (!string.IsNullOrWhiteSpace(targetPath) && seenDedupKeys.Contains("target:" + targetPath)) continue;

                var dedupKey = BuildDedupKey(displayName, targetPath, lnkPath);
                if (!seenDedupKeys.Add(dedupKey)) continue;
                seenDedupKeys.Add("name:" + displayName);
                if (!string.IsNullOrWhiteSpace(targetPath))
                {
                    seenDedupKeys.Add("target:" + targetPath);
                }

                var alias = ExtractAlias(targetPath, null);
                results.Add(new AppIndexEntry(
                    AppKey: "lnk:" + (string.IsNullOrWhiteSpace(targetPath) ? lnkPath : targetPath),
                    DisplayName: displayName,
                    LaunchTarget: lnkPath,
                    LaunchKind: AppLaunchKind.FileOrShortcut,
                    WorkingDirectory: workDir,
                    ExecutableAlias: alias,
                    Subtitle: null,
                    IconSourcePath: lnkPath));
            }
            catch
            {
                // Skip unreadable shortcuts gracefully.
            }
        }
    }

    private static (string? TargetPath, string? WorkingDir) ResolveShortcut(string lnkPath)
    {
        IShellLinkW? link = null;
        try
        {
            link = (IShellLinkW)new ShellLinkCoClass();
            if (link is IPersistFile persist)
            {
                persist.Load(lnkPath, 0);
            }

            var pathBuf = new StringBuilder(520);
            link.GetPath(pathBuf, pathBuf.Capacity, IntPtr.Zero, 0);
            var target = pathBuf.ToString().Trim();

            var dirBuf = new StringBuilder(520);
            link.GetWorkingDirectory(dirBuf, dirBuf.Capacity);
            var workDir = dirBuf.ToString().Trim();

            return (string.IsNullOrWhiteSpace(target) ? null : target,
                    string.IsNullOrWhiteSpace(workDir) ? null : workDir);
        }
        catch
        {
            return (null, null);
        }
        finally
        {
            if (link is not null) Marshal.ReleaseComObject(link);
        }
    }

    private static string BuildDedupKey(string displayName, string? targetPath, string fallback)
    {
        if (!string.IsNullOrWhiteSpace(targetPath)) return "target:" + targetPath;
        return "key:" + displayName + "|" + fallback;
    }

    private static string? ExtractAlias(string? targetPath, string? aumid)
    {
        if (!string.IsNullOrWhiteSpace(targetPath))
        {
            var fileName = Path.GetFileNameWithoutExtension(targetPath);
            if (!string.IsNullOrWhiteSpace(fileName))
            {
                return fileName;
            }
        }

        if (!string.IsNullOrWhiteSpace(aumid))
        {
            var bang = aumid.IndexOf('!');
            var pkg = bang > 0 ? aumid[..bang] : aumid;
            var under = pkg.IndexOf('_');
            if (under > 0) pkg = pkg[..under];
            var lastDot = pkg.LastIndexOf('.');
            var segment = lastDot >= 0 && lastDot < pkg.Length - 1 ? pkg[(lastDot + 1)..] : pkg;
            if (!string.IsNullOrWhiteSpace(segment))
            {
                return segment;
            }
        }

        return null;
    }

    private static bool IsNoiseEntry(string text)
    {
        foreach (var token in NoiseTokens)
        {
            if (text.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private enum SIGDN : uint
    {
        NORMALDISPLAY = 0x00000000
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PROPERTYKEY(Guid fmtid, uint pid)
    {
        public Guid fmtid = fmtid;
        public uint pid = pid;
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderItem(
        ref Guid rfid,
        uint flags,
        IntPtr hToken,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out object ppv);

    [ComImport]
    [Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig]
        int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);
        [PreserveSig]
        int GetParent(out IShellItem ppsi);
        [PreserveSig]
        int GetDisplayName(SIGDN sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
        [PreserveSig]
        int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        [PreserveSig]
        int Compare(IShellItem psi, uint hint, out int piOrder);
    }

    [ComImport]
    [Guid("7E9FB0D3-919F-4307-AB2E-9B1860310C93")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem2 : IShellItem
    {
        [PreserveSig] new int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);
        [PreserveSig] new int GetParent(out IShellItem ppsi);
        [PreserveSig] new int GetDisplayName(SIGDN sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
        [PreserveSig] new int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        [PreserveSig] new int Compare(IShellItem psi, uint hint, out int piOrder);
        [PreserveSig] int GetPropertyStore(int flags, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetPropertyStoreWithCreateObject(int flags, [MarshalAs(UnmanagedType.IUnknown)] object punkCreateObject, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetPropertyStoreForKeys(IntPtr rgKeys, uint cKeys, int flags, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetPropertyDescriptionList(ref PROPERTYKEY keyType, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int Update(IntPtr pbc);
        [PreserveSig] int GetProperty(ref PROPERTYKEY key, out IntPtr ppropvar);
        [PreserveSig] int GetCLSID(ref PROPERTYKEY key, out Guid pclsid);
        [PreserveSig] int GetFileTime(ref PROPERTYKEY key, out long pft);
        [PreserveSig] int GetInt32(ref PROPERTYKEY key, out int pi);
        [PreserveSig] int GetString(ref PROPERTYKEY key, [MarshalAs(UnmanagedType.LPWStr)] out string ppsz);
    }

    [ComImport]
    [Guid("70629033-E363-4A28-A567-0DB78006E6D7")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumShellItems
    {
        [PreserveSig]
        int Next(uint celt, out IShellItem rgelt, out uint pceltFetched);
        [PreserveSig]
        int Skip(uint celt);
        [PreserveSig]
        int Reset();
        [PreserveSig]
        int Clone(out IEnumShellItems ppenum);
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLinkCoClass;

    [ComImport]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
    }

    [ComImport]
    [Guid("0000010B-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
    }
}
