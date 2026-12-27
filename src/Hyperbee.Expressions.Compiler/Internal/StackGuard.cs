using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace Hyperbee.Expressions.Compiler.Internal;

/// <summary>
/// Continues a deep recursion on a new thread, so that a deeply nested tree can't overflow the stack,
/// which ends the process.
/// </summary>
internal static class StackGuard
{
    private const int StackSize = 16 * 1024 * 1024;

    /// <summary>True when the current stack has room for more calls.</summary>
    public static bool HasRoom => RuntimeHelpers.TryEnsureSufficientExecutionStack();

    /// <summary>Runs an action on a new stack, and waits for it. Ambient state goes with it.</summary>
    public static void Run( Action action, int stackSize = StackSize )
    {
        ExceptionDispatchInfo? failure = null;

        var thread = new Thread( () =>
        {
            try
            {
                action();
            }
            catch ( Exception ex )
            {
                failure = ExceptionDispatchInfo.Capture( ex );
            }
        }, stackSize )
        { IsBackground = true };

        thread.Start();
        thread.Join();

        failure?.Throw();
    }

    /// <summary>Runs a function on a new stack, and gives its result.</summary>
    public static T Run<T>( Func<T> function, int stackSize = StackSize )
    {
        T result = default!;
        Run( () => { result = function(); }, stackSize );

        return result;
    }
}

/// <summary>
/// A visitor that follows a tree of any depth.
/// </summary>
internal abstract class DeepVisitor : ExpressionVisitor
{
    public override Expression? Visit( Expression? node ) =>
        StackGuard.HasRoom ? base.Visit( node ) : VisitOnNewStack( node );

    // Apart from Visit, which would otherwise allocate for the lambda at every node

    private Expression? VisitOnNewStack( Expression? node ) => StackGuard.Run( () => base.Visit( node ) );
}
