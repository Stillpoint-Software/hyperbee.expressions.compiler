using System.Reflection;
using System.Reflection.Emit;

namespace Hyperbee.Expressions.Compiler.Lowering;

/// <summary>
/// A compiled lambda that captures variables. It is compiled once, and bound each time that the code
/// around it runs.
/// </summary>
internal sealed class ClosureTemplate
{
    /// <summary>The method that calls <see cref="Bind"/>.</summary>
    public static readonly MethodInfo InvokeBind = typeof( Func<object[], Delegate> ).GetMethod( "Invoke" )!;

    private readonly DynamicMethod _method;
    private readonly Type _delegateType;
    private readonly int _captureCount;
    private readonly object[] _constants;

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
        _constants.CopyTo( environment, _captureCount );
        return _method.CreateDelegate( _delegateType, environment );
    }
}
