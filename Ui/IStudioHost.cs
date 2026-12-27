using Avalonia.Media;
using SE2DecalStudio.Content;

namespace SE2DecalStudio.Ui;

/// <summary>
/// What the studio needs from the game. The view itself knows nothing about the game, so it can be tested without it and
/// shown somewhere else later, such as in the paint gun.
/// </summary>
internal interface IStudioHost
{
    PictureLibrary Library { get; }

    // The content, see CurrentContent.
    ContentRequest Wanted { get; }
    PreparedContent? Latest { get; }
    PreparedContent? Shown { get; }
    string? Error { get; }
    bool Busy { get; }
    int Version { get; }
    void Want(ContentRequest request, int delay);

    // The decal's size, in metres.
    (float Width, float Height) Size { get; }
    int SizeVersion { get; }
    float Factor { get; }
    void SetSize(float width, float height);
    void RestoreShape();
    void ResetSize();

    /// <summary>Any thread.</summary>
    void WriteForWindow(Raster picture);
    /// <summary>A picture that was written. Null if the game cannot take any more.</summary>
    IImage? ForWindow(string id);
    /// <summary>A white picture that was written, in a colour. Quick. Null if that does not work here.</summary>
    IImage? Tinted(string id, uint color);
    /// <summary>Lets the player choose files. Nothing if they cancel.</summary>
    Task<IReadOnlyList<string>> BrowsePictures();
    /// <summary>Opens a folder in Windows. Not on the window's thread, it can take a moment.</summary>
    void ShowFolder(string path);
    /// <summary>The game's window is the one the player uses now, not another program.</summary>
    bool InFront { get; }

    // Lost decals of this world.
    /// <summary>There is something to recover, or it is worth a look. False until that is known, and in someone else's world.</summary>
    bool CanRecover { get; }
    /// <summary>There are some that the player should know about.</summary>
    bool RecoverOffered { get; }
    /// <summary>Null until it was opened.</summary>
    RecoveryView? Recovery { get; }
    void OpenRecovery();
    /// <summary>Finds out whether there is anything, and ends showing it.</summary>
    void LookForRecovery();
    /// <param name="replace">All other decals of the world go.</param>
    void Recover(RecoveryEntry entry, IReadOnlyList<int> decals, bool replace);
    /// <summary>The ship of this entry is not to be suggested again.</summary>
    void Dismiss(RecoveryEntry entry);

    /// <summary>It is about a placed decal that is being changed.</summary>
    bool Editing { get; }
    /// <param name="place">Go on to aim and place the decal.</param>
    void Close(bool place);
    void Log(string text);
}
