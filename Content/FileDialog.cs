using System.Runtime.InteropServices;

namespace SE2DecalStudio.Content;

/// <summary>The Windows "open file" window. The game has none of its own.</summary>
internal static unsafe partial class FileDialog
{
    private const int MaxPath = 4096;
    private const int HideReadOnly = 0x4, NoChangeDir = 0x8, PathMustExist = 0x800, FileMustExist = 0x1000, Explorer = 0x80000;

    [StructLayout(LayoutKind.Sequential)]
    private struct OpenFileName
    {
        public int StructSize;
        public nint Owner, Instance;
        public char* Filter, CustomFilter;
        public int MaxCustomFilter, FilterIndex;
        public char* File;
        public int MaxFile;
        public char* FileTitle;
        public int MaxFileTitle;
        public char* InitialDir, Title;
        public int Flags;
        public short FileOffset, FileExtension;
        public char* DefaultExtension;
        public nint CustomData, Hook;
        public char* TemplateName;
        public nint Reserved;
        public int Reserved2, FlagsEx;
    }

    [LibraryImport("comdlg32.dll", EntryPoint = "GetOpenFileNameW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetOpenFileName(ref OpenFileName dialog);

    [LibraryImport("comdlg32.dll")]
    private static partial int CommDlgExtendedError();

    /// <summary>Shows it on a thread of its own, so the game keeps running. Null if the player cancels.</summary>
    /// <param name="owner">The game's window: the dialog stays in front of it.</param>
    public static Task<string?> OpenPng(nint owner)
    {
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { done.SetResult(Show(owner)); }
            catch (Exception ex) { done.SetException(ex); }
        }) { IsBackground = true, Name = "Decal Studio file dialog" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    private static string? Show(nint owner)
    {
        var file = new char[MaxPath];
        fixed (char* path = file, filter = "PNG pictures (*.png)\0*.png\0\0", title = "Choose a picture for the decal")
        {
            var dialog = new OpenFileName
            {
                StructSize = sizeof(OpenFileName), Owner = owner, Filter = filter, FilterIndex = 1, File = path, MaxFile = MaxPath,
                Title = title, Flags = HideReadOnly | NoChangeDir | PathMustExist | FileMustExist | Explorer,
            };
            if (GetOpenFileName(ref dialog))
                return new string(path);
        }
        int error = CommDlgExtendedError();
        return error == 0 ? null : throw new ContentException($"The file window could not be opened (error {error}). Paste the path instead.");
    }
}
