using System.Runtime.InteropServices;

namespace SE2DecalStudio.Content;

/// <summary>The Windows "open file" window. The game has none of its own.</summary>
internal static unsafe partial class FileDialog
{
    private const int Room = 1 << 18;       // characters, for the names of all chosen files: some thousands
    private const int HideReadOnly = 0x4, NoChangeDir = 0x8, PathMustExist = 0x800, FileMustExist = 0x1000, Several = 0x200, Explorer = 0x80000;
    private const int TooManyNames = 0x3003;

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

    /// <summary>Shows it on a thread of its own, so the game keeps running. Nothing if the player cancels.</summary>
    /// <param name="owner">The game's window: the dialog stays in front of it.</param>
    public static Task<IReadOnlyList<string>> OpenPictures(nint owner)
    {
        var done = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { done.SetResult(Show(owner)); }
            catch (Exception ex) { done.SetException(ex); }
        }) { IsBackground = true, Name = "Decal Studio file dialog" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    private static IReadOnlyList<string> Show(nint owner)
    {
        var file = new char[Room];
        fixed (char* path = file, filter = "Pictures (*.png, *.jpg)\0*.png;*.jpg;*.jpeg;*.jfif\0\0", title = "Choose one or more pictures")
        {
            var dialog = new OpenFileName
            {
                StructSize = sizeof(OpenFileName), Owner = owner, Filter = filter, FilterIndex = 1, File = path, MaxFile = Room,
                Title = title, Flags = HideReadOnly | NoChangeDir | PathMustExist | FileMustExist | Several | Explorer,
            };
            if (GetOpenFileName(ref dialog))
                return Chosen(file);
        }
        int error = CommDlgExtendedError();
        return error == 0 ? [] : error == TooManyNames ? throw new ContentException("Too many pictures at once. Choose fewer, or copy them with Open folder.") : throw new ContentException($"The file window could not be opened (error {error}). Copy the pictures with Open folder instead.");
    }

    /// <summary>What Windows leaves: the path of one file, or the folder and then the names of several, each with a zero after it and one more at the end.</summary>
    internal static IReadOnlyList<string> Chosen(ReadOnlySpan<char> text)
    {
        int end = text.IndexOf("\0\0");
        string[] parts = new string(end < 0 ? text : text[..end]).Split('\0');
        return parts is [var only] ? only.Length == 0 ? [] : [only] : parts.Skip(1).Select(name => Path.Combine(parts[0], name)).ToList();
    }
}
