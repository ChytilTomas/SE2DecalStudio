using System.Reflection;
using Keen.VRage.DCS.Components;
using SE2Core;

namespace SE2DecalStudio.Game;

/// <summary>
/// A new decal, and the preview of it, lies on top of the older ones. The renderer paints decals in the order of their places in its list, and gives a new one
/// any free place: with one free below an older decal, the new one was painted first and the old one over it.
/// So for our own decals the free places below the last used one are taken while the decal gets its own, and given back right after.
/// Runs where the renderer itself takes the place.
/// </summary>
internal static class OnTop
{
    private const string Ours = "SE2DecalStudio.";
    private const int Most = 20000;     // places to pass over; the list starts with 1000

    private static FieldInfo? _scene;
    private static PropertyInfo? _list, _last;
    private static MethodBase? _take, _give;

    private static object? _of;
    private static Func<int> _lastUsed = null!, _takeOne = null!;
    private static Action<int, bool> _giveBack = null!;

    public static void Declare(Feature f)
    {
        const string decal = "Keen.VRage.Render12.SceneSystem.Components.DecalEntityComponent";
        f.Prefix(decal, "OnAddedToScene", typeof(OnTop), nameof(BeforeAdded));
        f.Postfix(decal, "OnAddedToScene", typeof(OnTop), nameof(AfterAdded));
        _scene = f.NeedField("Keen.VRage.Render12.Core.CoreSystems", "GPUScene");
        _list = f.NeedProperty("Keen.VRage.Render12.SceneSystem.GPU.GPUSceneManager", "DecalEntityData");
        _last = f.NeedProperty("Keen.VRage.Render12.Core.Systems.SparseUpdateData", "MaxUsedIndex");
        _take = f.NeedMethod("Keen.VRage.Render12.Core.Systems.SparseUpdateData", "AllocateOne", []);
        _give = f.NeedMethod("Keen.VRage.Render12.Core.Systems.SparseUpdateData", "Deallocate", [typeof(int), typeof(bool)]);
    }

    private static void BeforeAdded(Component __instance, out List<int>? __state)
    {
        __state = null;
        if (!__instance.Entity.DebugName.StartsWith(Ours, StringComparison.Ordinal) || _list!.GetValue(_scene!.GetValue(null)) is not { } list)
            return;
        if (!ReferenceEquals(list, _of))
        {
            _lastUsed = _last!.GetMethod!.CreateDelegate<Func<int>>(list);
            _takeOne = ((MethodInfo)_take!).CreateDelegate<Func<int>>(list);
            _giveBack = ((MethodInfo)_give!).CreateDelegate<Action<int, bool>>(list);
            _of = list;
        }
        int last = _lastUsed();
        var below = new List<int>();
        try
        {
            while (below.Count < Most)
            {
                int place = _takeOne();
                if (place > last)
                {
                    _giveBack(place, true);
                    break;
                }
                below.Add(place);
            }
        }
        catch
        {
            GiveBack(below);
            throw;
        }
        __state = below;
    }

    private static void AfterAdded(List<int>? __state)
    {
        if (__state != null)
            GiveBack(__state);
    }

    private static void GiveBack(List<int> places)
    {
        foreach (int place in places)
            _giveBack(place, true);
    }
}
