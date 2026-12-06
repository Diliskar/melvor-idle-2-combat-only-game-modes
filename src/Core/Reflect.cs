using System;
using System.Collections.Concurrent;
using System.Reflection;

namespace CombatOnlyGamemodes.Core;

/// <summary>A private game member the mod relies on is not there (or has another type): the game was probably updated.</summary>
public sealed class GameMemberMissingException(string member, string detail)
    : Exception($"The game member {member} was not found ({detail}). The game was updated? This mod needs an update.")
{
    public string Member { get; } = member;
}

/// <summary>
/// Reads private game properties by name. Every use names the decompiled file and line it relies on at the call
/// site. A missing member throws <see cref="GameMemberMissingException"/> instead of a bare reflection error.
/// </summary>
public static class Reflect
{
    const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic;
    static readonly ConcurrentDictionary<(Type, string, bool), PropertyInfo> s_properties = new();

    /// <summary>The value of a static property (public or not) of <paramref name="type"/>.</summary>
    public static T GetStatic<T>(Type type, string name) => Read<T>(Find(type, name, isStatic: true), null);

    /// <summary>The value of an instance property (public or not) of <paramref name="target"/>, declared on <typeparamref name="TOwner"/>.</summary>
    public static T Get<TOwner, T>(TOwner target, string name) where TOwner : notnull =>
        Read<T>(Find(typeof(TOwner), name, isStatic: false), target);

    static PropertyInfo Find(Type type, string name, bool isStatic) =>
        s_properties.GetOrAdd((type, name, isStatic), key =>
            key.Item1.GetProperty(key.Item2, Any | (key.Item3 ? BindingFlags.Static : BindingFlags.Instance))
            ?? throw new GameMemberMissingException($"{key.Item1.FullName}.{key.Item2}", "no such property"));

    static T Read<T>(PropertyInfo property, object? target)
    {
        string member = $"{property.DeclaringType?.FullName}.{property.Name}";
        if (!typeof(T).IsAssignableFrom(property.PropertyType))
            throw new GameMemberMissingException(member, $"it is a {property.PropertyType.Name}, expected {typeof(T).Name}");
        return (T)property.GetValue(target)!;
    }
}
