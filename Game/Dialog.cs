using Keen.Game2.Client.UI.Library;
using Keen.Game2.Client.UI.Library.Dialogs;
using Keen.Game2.Client.UI.Library.Dialogs.TwoOptionsDialog;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Localization;
using Keen.VRage.Library.Utils;
using Keen.VRage.UI.Screens;
using SE2Core;

namespace SE2DecalStudio.Game;

/// <summary>A question in the game's own dialog. Only its first button does anything, in the next client tick. All on the game's main thread.</summary>
internal static class Dialog
{
    private static IObservableDisposable? _screen;
    private static Action? _confirmed;

    /// <summary>From the question to its answer, however it is closed. While it fades out, the game has the input again.</summary>
    public static bool IsOpen => _screen != null;

    /// <summary>"Cancel" is chosen when it opens, for whoever answers with a key. Throws if it cannot be shown: then nothing is done.</summary>
    /// <param name="yes">The word on the button that does it.</param>
    public static void Ask(Session client, string title, string text, string yes, Action then)
    {
        Close();
        // As the game's own ShowDialog does, but the player must not walk or paint on below it.
        IObservableDisposable screen = client.Get<SharedUIComponent>().CreateScreen<DialogPresenterScreen>(
            new DialogPresenterScreenViewModel(Question(title, text, yes, then)) { AllowsInputBelowUI = false, AllowsInputFromLowerScreens = false }, showCursor: true, ScreenLayer.Top);
        _screen = screen;
        screen.OnDisposing += Answered;
        screen.OnDisposed += Answered;
        void Answered(IObservableDisposable _)
        {
            if (ReferenceEquals(_screen, screen))
                _screen = null;
        }
    }

    /// <summary>What it says, and that nothing but its first button confirms it.</summary>
    internal static TwoOptionsDialogViewModel Question(string title, string text, string yes, Action then)
    {
        var words = new TwoOptionsDialogDefinition();
        words.Init(new TwoOptionsDialogDefinitionObjectBuilder
        {
            Title = Text(title), Content = Text(text), ConfirmOption = Text(yes), CancelOption = Text("Cancel"), SelectedOption = TwoOptionsDialogSelectedOption.Cancel,
        });
        return new(words) { ConfirmAction = () => _confirmed = then };
    }

    /// <summary>Does what was confirmed.</summary>
    public static void Tick()
    {
        if (_confirmed is not { } then)
            return;
        _confirmed = null;
        then();
    }

    /// <summary>What was asked does not count any more.</summary>
    public static void Close()
    {
        IObservableDisposable? screen = _screen;
        (_screen, _confirmed) = (null, null);
        try { screen?.Dispose(); }
        catch (Exception ex) { Log.Write($"Dialog: could not be closed: {ex}"); }
    }

    /// <summary>A text of our own where the game wants the name of one of its texts: it shows those that it does not know. Braces would be commands in it.</summary>
    public static LocKey Text(string text) => LocKey.FromString(text.Replace('{', '(').Replace('}', ')'));
}
