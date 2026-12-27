using System.Reflection;
using System.Reflection.Emit;

namespace Hyperbee.Expressions.Compiler.Lowering;

/// <summary>
/// Binds a method to its first argument with a C# closure, which needs nothing from the runtime but memory.
/// </summary>
internal static class ClosureWrapper
{
    private static readonly Dictionary<Type, MethodInfo> Wrappers = typeof( ClosureWrapper )
        .GetMethods( BindingFlags.NonPublic | BindingFlags.Static )
        .Where( method => method.Name == nameof( Wrap ) )
        .ToDictionary( method => Definition( method.ReturnType.GetGenericArguments()[1] ) );

    /// <summary>
    /// Makes the function that binds the method to an array. Returns null for a delegate type that has no
    /// wrapper: any but a <c>Func</c> or an <c>Action</c> with up to four parameters.
    /// </summary>
    public static Func<object[], Delegate>? Create( DynamicMethod method, Type delegateType )
    {
        if ( !Wrappers.TryGetValue( Definition( delegateType ), out var wrapper ) )
            return null;

        var arguments = delegateType.GetGenericArguments();

        // Func and Action take a Span, but the wrapper would have to keep it in a closure

        if ( Array.Exists( arguments, type => type.IsByRefLike ) )
            return null;

        if ( wrapper.IsGenericMethodDefinition )
            wrapper = wrapper.MakeGenericMethod( arguments );

        var unbound = method.CreateDelegate( wrapper.GetParameters()[0].ParameterType );

        return (Func<object[], Delegate>) wrapper.Invoke( null, [unbound] )!;
    }

    private static Type Definition( Type type ) => type.IsGenericType ? type.GetGenericTypeDefinition() : type;

    // Each closure has its own copy of the method, so that a call reads it from one object and not two

    private static Func<object[], Action> Wrap( Action<object[]> f ) =>
        e => { var g = f; return () => g( e ); };

    private static Func<object[], Action<T1>> Wrap<T1>( Action<object[], T1> f ) =>
        e => { var g = f; return a => g( e, a ); };

    private static Func<object[], Action<T1, T2>> Wrap<T1, T2>( Action<object[], T1, T2> f ) =>
        e => { var g = f; return ( a, b ) => g( e, a, b ); };

    private static Func<object[], Action<T1, T2, T3>> Wrap<T1, T2, T3>( Action<object[], T1, T2, T3> f ) =>
        e => { var g = f; return ( a, b, c ) => g( e, a, b, c ); };

    private static Func<object[], Action<T1, T2, T3, T4>> Wrap<T1, T2, T3, T4>( Action<object[], T1, T2, T3, T4> f ) =>
        e => { var g = f; return ( a, b, c, d ) => g( e, a, b, c, d ); };

    private static Func<object[], Func<TResult>> Wrap<TResult>( Func<object[], TResult> f ) =>
        e => { var g = f; return () => g( e ); };

    private static Func<object[], Func<T1, TResult>> Wrap<T1, TResult>( Func<object[], T1, TResult> f ) =>
        e => { var g = f; return a => g( e, a ); };

    private static Func<object[], Func<T1, T2, TResult>> Wrap<T1, T2, TResult>( Func<object[], T1, T2, TResult> f ) =>
        e => { var g = f; return ( a, b ) => g( e, a, b ); };

    private static Func<object[], Func<T1, T2, T3, TResult>> Wrap<T1, T2, T3, TResult>( Func<object[], T1, T2, T3, TResult> f ) =>
        e => { var g = f; return ( a, b, c ) => g( e, a, b, c ); };

    private static Func<object[], Func<T1, T2, T3, T4, TResult>> Wrap<T1, T2, T3, T4, TResult>( Func<object[], T1, T2, T3, T4, TResult> f ) =>
        e => { var g = f; return ( a, b, c, d ) => g( e, a, b, c, d ); };
}
