using System;
using System.Collections;
using System.Linq.Expressions;
using System.Reflection;
using Verse;

namespace WhiteGiver.Monolyn.PerfFix;

/// <summary>
/// Tiny compiled-accessor factory. Delegates are created once at install time so hot paths do
/// not pay reflection cost or boxing for value-typed members.
/// </summary>
internal static class Reflect
{
    internal static Func<object, T> FieldGetter<T>(FieldInfo field)
    {
        ParameterExpression instance = Expression.Parameter(typeof(object), "instance");
        return Expression.Lambda<Func<object, T>>(
            Expression.Field(Expression.Convert(instance, field.DeclaringType!), field),
            instance).Compile();
    }

    internal static Action<object, T> FieldSetter<T>(FieldInfo field)
    {
        ParameterExpression instance = Expression.Parameter(typeof(object), "instance");
        ParameterExpression value = Expression.Parameter(typeof(T), "value");
        return Expression.Lambda<Action<object, T>>(
            Expression.Assign(
                Expression.Field(Expression.Convert(instance, field.DeclaringType!), field),
                value),
            instance,
            value).Compile();
    }

    /// <summary>Instance method with no parameters returning <typeparamref name="TResult"/>.</summary>
    internal static Func<object, TResult> Call<TResult>(MethodInfo method)
    {
        ParameterExpression instance = Expression.Parameter(typeof(object), "instance");
        return Expression.Lambda<Func<object, TResult>>(
            Expression.Call(Expression.Convert(instance, method.DeclaringType!), method),
            instance).Compile();
    }

    /// <summary>Instance method with no parameters returning void.</summary>
    internal static Action<object> CallVoid(MethodInfo method)
    {
        ParameterExpression instance = Expression.Parameter(typeof(object), "instance");
        return Expression.Lambda<Action<object>>(
            Expression.Call(Expression.Convert(instance, method.DeclaringType!), method),
            instance).Compile();
    }

    /// <summary>Static method with no parameters returning void.</summary>
    internal static Action CallStaticVoid(MethodInfo method)
    {
        return Expression.Lambda<Action>(Expression.Call(method)).Compile();
    }

    internal static Func<object, TProperty> PropertyGetter<TProperty>(Type owner, string name)
    {
        PropertyInfo property = owner.GetProperty(name, BindingFlags.Public | BindingFlags.Instance)
            ?? throw new MissingMemberException(owner.FullName, name);
        ParameterExpression instance = Expression.Parameter(typeof(object), "instance");
        return Expression.Lambda<Func<object, TProperty>>(
            Expression.Property(Expression.Convert(instance, owner), property),
            instance).Compile();
    }

    /// <summary>Instance field exposed as a non-generic IEnumerable (e.g. HashSet&lt;Thing&gt;).</summary>
    internal static Func<object, IEnumerable> FieldAsEnumerableGetter(FieldInfo field)
    {
        ParameterExpression instance = Expression.Parameter(typeof(object), "instance");
        return Expression.Lambda<Func<object, IEnumerable>>(
            Expression.Convert(
                Expression.Field(Expression.Convert(instance, field.DeclaringType!), field),
                typeof(IEnumerable)),
            instance).Compile();
    }

    /// <summary>Static field exposed as a non-generic IEnumerable.</summary>
    internal static Func<IEnumerable> StaticAsEnumerableGetter(FieldInfo field)
    {
        return Expression.Lambda<Func<IEnumerable>>(
            Expression.Convert(Expression.Field(null, field), typeof(IEnumerable))).Compile();
    }

    /// <summary>Public Count property of a collection type, reading without boxing.</summary>
    internal static Func<object, int> CountGetter(Type collectionType)
    {
        return PropertyGetter<int>(collectionType, "Count");
    }

    /// <summary>
    /// Closed delegate for ThingCompUtility.TryGetComp&lt;T&gt;(Thing), so modules can fetch a
    /// specific upstream comp without a compile-time reference to its type.
    /// </summary>
    internal static Func<Thing, ThingComp?>? TryGetCompAccessor(Type compType)
    {
        MethodInfo? generic = null;
        foreach (MethodInfo candidate in typeof(ThingCompUtility).GetMethods(BindingFlags.Public | BindingFlags.Static))
        {
            if (candidate.Name == nameof(ThingCompUtility.TryGetComp)
                && candidate.IsGenericMethodDefinition
                && candidate.GetGenericArguments().Length == 1
                && candidate.GetParameters().Length == 1)
            {
                generic = candidate;
                break;
            }
        }

        if (generic == null)
        {
            MonolynPerfFix.Warn("ThingCompUtility.TryGetComp<T>(Thing) not found; related module will be skipped.");
            return null;
        }

        MethodInfo closed = generic.MakeGenericMethod(compType);
        return (Func<Thing, ThingComp?>)closed.CreateDelegate(typeof(Func<Thing, ThingComp?>));
    }
}
