using System.Reflection;
using System.Runtime.CompilerServices;

namespace SE2DecalStudio;

/// <summary>
/// Looks through everything that the static fields of an assembly lead to, for objects that should be gone. For the log only, when a world that was left stays in memory:
/// it says whether that is because of this plugin. Weak references do not count. No game types, so it can be tested offline.
/// </summary>
internal static class Holds
{
    private const int Most = 200000;        // objects

    /// <param name="gone">Whether an object should be gone.</param>
    /// <param name="foreign">What belongs to somebody else: asked for, but not looked into.</param>
    /// <returns>The way to each that was found, a few at the most; and whether all was looked at.</returns>
    public static (List<string> Found, bool All) Find(IEnumerable<Type> types, Func<object, bool> gone, Func<Type, bool> foreign, int most = 5)
    {
        const BindingFlags own = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        var found = new List<string>();
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var open = new Queue<(object Value, string Way)>();
        var fields = new Dictionary<Type, FieldInfo[]>();
        bool all = true;
        foreach (Type type in types.Where(t => !t.ContainsGenericParameters))
            foreach (FieldInfo field in type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Where(f => !f.IsLiteral && Matters(f.FieldType)))
                Look(field, null, $"{type.Name}.{Name(field)}");
        while (open.TryDequeue(out var next) && found.Count < most)
        {
            if (seen.Count > Most)
                return (found, false);
            Type type = next.Value.GetType();
            if (next.Value is Array array)
            {
                if (!Matters(type.GetElementType()!))
                    continue;
                try
                {
                    foreach (object? item in array)
                        Add(item, next.Way + "[]");
                }
                catch (InvalidOperationException) { all = false; }
                continue;
            }
            if (!fields.TryGetValue(type, out FieldInfo[]? inside))
            {
                var list = new List<FieldInfo>();
                for (Type? t = type; t != null && t != typeof(object); t = t.BaseType)
                    list.AddRange(t.GetFields(own).Where(f => Matters(f.FieldType)));
                fields.Add(type, inside = [.. list]);
            }
            foreach (FieldInfo field in inside)
                Look(field, next.Value, $"{next.Way}.{Name(field)}");
        }
        return (found, all && open.Count == 0);

        void Look(FieldInfo field, object? of, string way)
        {
            try { Add(field.GetValue(of), way); }
            catch (Exception ex) when (ex is TargetInvocationException or TypeInitializationException or NotSupportedException or FieldAccessException) { all = false; }
        }

        void Add(object? value, string way)
        {
            if (value == null || found.Count >= most || value is string or Pointer or MemberInfo or Assembly or Module || IsWeak(value.GetType()))
                return;
            if (gone(value))
                found.Add(way);
            else if (!value.GetType().IsValueType && !seen.Add(value))
                return;
            // Those of others lead everywhere; but a structure is only a part of what it is in.
            else if (value.GetType().IsValueType || !foreign(value.GetType()))
                open.Enqueue((value, way));
        }

        static string Name(FieldInfo field) => field.Name is ['<', ..] name && name.IndexOf('>') is > 1 and var end ? name[1..end] : field.Name;
    }

    private static bool IsWeak(Type type) => type == typeof(WeakReference) || (type.IsGenericType && type.GetGenericTypeDefinition() is var t && (t == typeof(WeakReference<>) || t == typeof(ConditionalWeakTable<,>)));

    private static bool Matters(Type type) => !type.IsPrimitive && !type.IsEnum && !type.IsPointer && !type.IsByRefLike && type != typeof(string) && type != typeof(decimal) && !(type.IsArray && !Matters(type.GetElementType()!));
}
