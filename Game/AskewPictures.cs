using SE2Core;
using SE2DecalStudio.Content;

namespace SE2DecalStudio.Game;

/// <summary>
/// The whole picture drawn askew, for slopes under a preview that still moves. How it lies there depends only on how the slope is turned, not on
/// where the picture is, so a hull needs a few of them and each is made once. Less sharp than the masks that follow when the preview rests.
/// Client scene tick only.
/// </summary>
internal static class AskewPictures
{
    private const int Most = 16;        // about 3 MB each
    private const long InUse = 1000, Held = 120;       // milliseconds
    private const long MaxBytes = 1L << 30;

    private sealed class Made(DecalTexture texture)
    {
        public readonly DecalTexture Texture = texture;
        public readonly TexturePin Pin = new(texture);
        public long Used = Environment.TickCount64;
    }

    private static readonly Dictionary<PictureSkew, Made> Pictures = new();
    private static readonly Dictionary<PictureSkew, (long Since, long Last)> Wanted = new();
    private static string? _asset;
    private static (string Asset, PictureSkew Skew, Task<string> Picture)? _making;
    private static bool _failed, _fullLogged;

    /// <summary>Null while it is being made. Call every frame.</summary>
    public static DecalTexture? For(DecalAsset asset, PictureSkew skew)
    {
        if (_asset != asset.Id)
        {
            Drop();
            _asset = asset.Id;
        }
        skew = skew.Rounded();
        if (_making is { Picture.IsCompleted: true } done)
        {
            _making = null;
            if (done.Picture.IsFaulted)
            {
                _failed = true;
                Log.Write($"Wrap: slopes that lie askew stay empty while the preview moves: {done.Picture.Exception!.InnerException}");
            }
            else if (done.Asset == _asset)
                Pictures[done.Skew] = new Made(DecalTexture.Get(done.Picture.Result));
        }
        if (Pictures.TryGetValue(skew, out Made? made))
        {
            made.Used = Environment.TickCount64;
            return made.Pin.Ready ? made.Texture : null;
        }
        if (_failed || CurrentContent.Busy || !IsHeld(skew) || _making != null || !HasRoom())
            return null;
        if (DecalTexture.Written(TextureUse.Askew) > MaxBytes || !TextureSlots.ForExtras)
        {
            if (!_fullLogged)
                Log.Write("Wrap: no more slopes that lie askew in moving previews until the game is restarted. They appear when the preview rests.");
            _fullLogged = true;
            return null;
        }
        _making = (asset.Id, skew, Task.Run(() =>
        {
            Raster picture = PictureStore.Get(asset, Math.Sqrt(PicturePieces.Few / 2.0 / ((long)asset.Width * asset.Height))).Skewed(skew);
            DecalTexture.Write(picture, TextureUse.Askew, false);
            return picture.Id;
        }));
        return null;
    }

    /// <summary>While the picture turns, each moment has another one: none of them would be ready in time.</summary>
    private static bool IsHeld(PictureSkew skew)
    {
        long now = Environment.TickCount64;
        if (Wanted.Count > 64)
            Wanted.Clear();
        long since = Wanted.TryGetValue(skew, out var before) && now - before.Last < Held ? before.Since : now;
        Wanted[skew] = (since, now);
        return now - since >= Held;
    }

    /// <summary>Lets go of the one that was not needed for the longest time, if there are too many.</summary>
    private static bool HasRoom()
    {
        if (Pictures.Count < Most)
            return true;
        var (skew, oldest) = Pictures.MinBy(p => p.Value.Used);
        if (Environment.TickCount64 - oldest.Used < InUse)
            return false;
        oldest.Pin.Dispose();
        return Pictures.Remove(skew);
    }

    /// <summary>When the preview ends or shows another picture.</summary>
    public static void Drop()
    {
        foreach (Made made in Pictures.Values)
            made.Pin.Dispose();
        Pictures.Clear();
        Wanted.Clear();
        (_asset, _failed) = (null, false);
    }
}
