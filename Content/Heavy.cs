using System.Runtime.CompilerServices;

namespace SE2DecalStudio.Content;

internal static class Heavy
{
    /// <summary>
    /// For compressing a picture. .NET compiles a method quickly and badly at first, and properly only once nothing new has been compiled for a moment. In a game that
    /// is always loading something, that moment can take long to come: a large picture then takes seven times as long. With this it is compiled properly at once. Nothing else gains from it.
    /// </summary>
    public const MethodImplOptions Work = MethodImplOptions.AggressiveOptimization;
}
