using System.Reflection;
using System.Reflection.Emit;

namespace Hyperbee.Expressions.Compiler.Lowering;

/// <summary>
/// A compiled lambda that captures variables. It is compiled once, and bound each time that the code
/// around it runs.
/// </summary>
/// <remarks>
/// The runtime can bind the method itself, but that takes it about as long as 200 calls of a small lambda.
/// So it makes one delegate, and each closure is a copy of that with variables of its own.
/// </remarks>
internal sealed class ClosureTemplate
{
    /// <summary>The method that calls <see cref="Bind"/>.</summary>
    public static readonly MethodInfo InvokeBind = typeof( Func<object[], Delegate> ).GetMethod( "Invoke" )!;

    private readonly DynamicMethod _method;
    private readonly Type _delegateType;
    private readonly object[]? _constants;

    private Delegate? _original;

    public ClosureTemplate( DynamicMethod method, Type delegateType, object[] constants )
    {
        _method = method;
        _delegateType = delegateType;

        // .NET's compiler has no array here either, when there are no constants

        _constants = constants.Length > 0 ? constants : null;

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

    private Delegate CreateDelegate( object[] variables )
    {
        // All closures of the lambda share the constants

        if ( !DelegateCopier.IsSupported )
            return _method.CreateDelegate( _delegateType, ClosureTarget.Create( _constants, variables ) );

        // Two threads can both make the original, which is harmless

        _original ??= _method.CreateDelegate( _delegateType, ClosureTarget.Create( null, null ) );

        return DelegateCopier.Copy( _original, _constants, variables );
    }
}
