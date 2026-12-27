using System.Runtime.InteropServices;

namespace EmbyLauncher.App.Services;

/// <summary>
/// Native Windows multi-folder picker (IFileOpenDialog with FOS_PICKFOLDERS |
/// FOS_ALLOWMULTISELECT), with a single-folder FolderBrowserDialog fallback.
/// Used by the integrated standalone server setup/management pages.
/// </summary>
public static class ServerFolderPicker
{
    private const uint FOS_PICKFOLDERS = 0x20;
    private const uint FOS_ALLOWMULTISELECT = 0x200;
    private const uint FOS_PATHMUSTEXIST = 0x800;
    private const int SIGDN_FILESYSPATH = unchecked((int)0x80058000);

    public static List<string> PickFolders(IntPtr ownerHandle)
    {
        try
        {
            var results = PickWithShellDialog(ownerHandle);
            if (results.Count > 0) return results;
        }
        catch { /* fall back to single-folder dialog */ }

        try
        {
            using var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "Select a media folder",
                UseDescriptionForTitle = true,
                ShowNewFolderButton = false
            };
            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK &&
                !string.IsNullOrWhiteSpace(dialog.SelectedPath))
                return new List<string> { dialog.SelectedPath };
        }
        catch { /* headless / UI unavailable */ }
        return new List<string>();
    }

    private static List<string> PickWithShellDialog(IntPtr ownerHandle)
    {
        var dialog = (IFileOpenDialog)new FileOpenDialogClass();
        dialog.SetOptions(FOS_PICKFOLDERS | FOS_ALLOWMULTISELECT | FOS_PATHMUSTEXIST);
        dialog.SetTitle("Select one or more media folders");
        var hr = dialog.Show(ownerHandle);
        if (hr != 0) return new List<string>();
        dialog.GetResults(out var items);
        items.GetCount(out var count);
        var paths = new List<string>();
        for (uint i = 0; i < count; i++)
        {
            items.GetItemAt(i, out var item);
            var hrName = item.GetDisplayName(SIGDN_FILESYSPATH, out var name);
            if (hrName == 0 && !string.IsNullOrWhiteSpace(name))
                paths.Add(name);
            if (item is not null) Marshal.ReleaseComObject(item);
        }
        if (items is not null) Marshal.ReleaseComObject(items);
        if (dialog is not null) Marshal.ReleaseComObject(dialog);
        return paths;
    }

    [ComImport, Guid("DC69C5CE-D14A-4012-AC0C-2903D2E26AF7")]
    private class FileOpenDialogClass { }

    [ComImport, Guid("d57a778a-87b2-4798-9ce0-2f8d0d13f4dc"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOpenDialog
    {
        [PreserveSig] int Show(IntPtr hwnd);
        [PreserveSig] int SetFileTypes(uint cFileTypes, IntPtr rgFilterSpec);
        [PreserveSig] int SetFileTypeIndex(uint iFileType);
        [PreserveSig] int GetFileTypeIndex(out uint piFileType);
        [PreserveSig] int Advise(IntPtr pfde, out uint pdwCookie);
        [PreserveSig] int Unadvise(uint dwCookie);
        [PreserveSig] int SetOptions(uint fos);
        [PreserveSig] int GetOptions(out uint pfos);
        [PreserveSig] int SetDefaultFolder(IntPtr psi);
        [PreserveSig] int SetFolder(IntPtr psi);
        [PreserveSig] int GetFolder(out IntPtr ppsi);
        [PreserveSig] int GetCurrentSelection(out IntPtr ppsi);
        [PreserveSig] int SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        [PreserveSig] int GetFileName(out IntPtr pszName);
        [PreserveSig] int SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        [PreserveSig] int SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        [PreserveSig] int SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        [PreserveSig] int GetResult(out IntPtr ppsi);
        [PreserveSig] int AddPlace(IntPtr psi, uint fdap);
        [PreserveSig] int SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszExtension);
        [PreserveSig] int Close(int hr);
        [PreserveSig] int SetClientGuid(ref Guid guid);
        [PreserveSig] int ClearClientData();
        [PreserveSig] int SetFilter(IntPtr pFilter);
        [PreserveSig] int GetResults(out IShellItemArray ppenum);
        [PreserveSig] int GetSelectedItems(out IShellItemArray ppsai);
    }

    [ComImport, Guid("b63ea76d-1f85-456f-a19c-48159efa858b"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemArray
    {
        [PreserveSig] int GetCount(out uint pdwCount);
        [PreserveSig] int GetItemAt(uint dwIndex, out IShellItem ppsi);
        [PreserveSig] int GetProperties(IntPtr propkeyArray, out IntPtr props);
        [PreserveSig] int GetPropertyStore(uint flags, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetPropertyDescriptionList(IntPtr propkeyArray, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetAttributes(uint dwAttribFlags, uint sfgaoMask, out uint psfgaoAttribs);
        [PreserveSig] int EnumItems(out IntPtr ppenum);
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e258c0a42a"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetParent(out IShellItem ppsi);
        [PreserveSig] int GetDisplayName(int sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
        [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        [PreserveSig] int Compare(IntPtr psi, uint hint, out int piOrder);
        [PreserveSig] int GetShellPath(out IntPtr pszPath);
        [PreserveSig] int GetPath(out IntPtr pszPath);
    }
}
