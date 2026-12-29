using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using Hyperbee.Expressions.Compiler.Internal;
using Hyperbee.Expressions.CompilerServices;

namespace Hyperbee.Expressions.Compiler.Lowering;

/// <summary>
/// Moves an exception filter that has a try expression into a method of its own.
/// </summary>
/// <remarks>
/// The runtime allows no exception block inside a filter, but a filter can call a method that has
/// one. The filter becomes a nested lambda that is called in place, so it shares the variables
/// around it as any other lambda does. A filter without a try stays as it is.
/// </remarks>
internal sealed class FilterMethod : DeepVisitor
{
    private static readonly MethodInfo InvokeFilter = typeof( Func<bool> ).GetMethod( nameof( Func<bool>.Invoke ) )!;

    private bool _hasTry;
    private bool _readsUnshareable;

    private FilterMethod()
    {
    }

    /// <summary>
    /// Returns the clause with its filter in a method of its own, or the same clause when the filter
    /// needs none or can't have one.
    /// </summary>
    public static CatchBlock Separate( CatchBlock node )
    {
        if ( node.Filter == null )
            return node;

        var scan = Scan( node.Filter );

        // The lowerer refuses a filter that can't be moved

        if ( !scan._hasTry || scan._readsUnshareable )
            return node;

        // A call, because an Invoke of a lambda is inlined

        return node.Update( node.Variable, Expression.Call( Expression.Lambda<Func<bool>>( node.Filter ), InvokeFilter ), node.Body );
    }

    private static FilterMethod Scan( Expression filter )
    {
        var scan = new FilterMethod();
        scan.Visit( filter );
        return scan;
    }

    protected override Expression VisitTry( TryExpression node )
    {
        _hasTry = true;
        return base.VisitTry( node );
    }

    // A lambda can't share a reference, a type that lives on the stack, or a state machine whose
    // type is still being built

    protected override Expression VisitParameter( ParameterExpression node )
    {
        if ( node.IsByRef || node.Type is TypeBuilder || node.Type.IsByRefLike )
            _readsUnshareable = true;

        return node;
    }

    // A lambda has a frame of its own, unless it runs in place

    protected override Expression VisitLambda<T>( Expression<T> node ) => node;

    protected override Expression VisitInvocation( InvocationExpression node )
    {
        if ( InvocationInliner.CanInline( node, out var lambda ) )
            Visit( lambda!.Body );

        return base.VisitInvocation( node );
    }

    protected override Expression VisitBinary( BinaryExpression node )
    {
        if ( node.Conversion != null )
            Visit( node.Conversion.Body );

        return base.VisitBinary( node );
    }

    protected override Expression VisitUnary( UnaryExpression node ) =>
        node.NodeType == ExpressionType.Quote ? node : base.VisitUnary( node );

    protected override Expression VisitExtension( Expression node )
    {
        // A custom expression can have a try that only its reduced form shows. A coroutine block
        // runs in a method of its own.

        if ( node is ICoroutineBoundary || node.NodeType != ExpressionType.Extension )
            return node;

        if ( !node.CanReduce )
            return base.VisitExtension( node );

        Visit( node.Reduce() );
        return node;
    }
}
