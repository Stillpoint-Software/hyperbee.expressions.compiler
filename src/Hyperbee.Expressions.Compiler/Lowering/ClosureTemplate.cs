using System.Reflection;
using System.Reflection.Emit;

namespace Hyperbee.Expressions.Compiler.Lowering;

/// <summary>
/// A compiled lambda that captures variables. It is compiled once, and bound each time that the code
/// around it runs.
/// </summary>
/// <remarks>
/// The runtime can bind the method itself, which takes it about as long as 200 calls of a small lambda.
/// A wrapper is made more than ten times faster, but adds a call to each call. Code that makes a closure
/// once may call it a million times, and code that makes one in a loop mostly calls each a few times. So
/// the first closures are bound by the runtime, and the ones after that are wrappers.
/// </remarks>
internal sealed class ClosureTemplate
{
    /// <summary>How many closures the runtime binds.</summary>
    internal const int DirectCount = 32;

    /// <summary>The method that calls <see cref="Bind"/>.</summary>
    public static readonly MethodInfo InvokeBind = typeof( Func<object[], Delegate> ).GetMethod( "Invoke" )!;

    private readonly DynamicMethod _method;
    private readonly Type _delegateType;
    private readonly int _captureCount;
    private readonly object[] _constants;

    private int _count;
    private Func<object[], Delegate>? _wrap;

    public ClosureTemplate( DynamicMethod method, Type delegateType, int captureCount, object[] constants )
    {
        _method = method;
        _delegateType = delegateType;
        _captureCount = captureCount;
        _constants = constants;

        Bind = CreateDelegate;
    }

    /// <summary>
    /// Makes the delegate of the lambda from an array with the boxes of the captured variables.
    /// </summary>
    /// <remarks>
    /// Called through a delegate, so that the runtime can't inline it. It otherwise inlines the whole
    /// creation of a delegate into each method that makes a closure, which takes it a millisecond.
    /// </remarks>
    public Func<object[], Delegate> Bind { get; }

    /// <summary>The length of the array: the boxes, and then room for the constants.</summary>
    public int EnvironmentSize => _captureCount + _constants.Length;

    private Delegate CreateDelegate( object[] environment )
    {
        if ( _constants.Length > 0 )
            _constants.CopyTo( environment, _captureCount );

        if ( _wrap is { } wrap )
            return wrap( environment );

        // Threads can lose a count here, or make the wrapper twice. Either is harmless.

        if ( ++_count == DirectCount )
            _wrap = ClosureWrapper.Create( _method, _delegateType );

        return _method.CreateDelegate( _delegateType, environment );
    }
}
