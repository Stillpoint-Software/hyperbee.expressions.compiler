using System.Linq.Expressions;
using Hyperbee.Expressions.Compiler.Internal;
using Hyperbee.Expressions.CompilerServices;

namespace Hyperbee.Expressions.Compiler.Lowering;

/// <summary>
/// Replaces every custom expression with what it reduces to, and every operator that has a
/// conversion lambda with one that invokes it.
/// </summary>
/// <remarks>
/// A custom expression can declare variables that only its reduced form shows. For, ForEach
/// and Using all do. Capture analysis has to see those declarations, or it takes the variable
/// for one that is not shared and a nested lambda gets a copy that is never assigned.
///
/// The same goes for a conversion lambda, which runs in place: what it declares belongs to the
/// frame around it.
///
/// The tree is reduced once and then both analyzed and lowered, rather than reduced again by
/// each. A second reduction can declare new variable objects, which the first knows nothing of.
/// </remarks>
internal sealed class ExtensionReducer : DeepVisitor
{
    // Stateless, so the shared instances are safe across threads
    private static readonly ExtensionReducer Instance = new( isQuoted: false );
    private static readonly ExtensionReducer Quoted = new( isQuoted: true );

    private readonly bool _isQuoted;

    private ExtensionReducer( bool isQuoted ) => _isQuoted = isQuoted;

    public static T Reduce<T>( T node ) where T : Expression => (T) Instance.Visit( node )!;

    // A quoted lambda is data, so its operators stay as they are. Its custom expressions are
    // still reduced, because it can share variables with the code around it.

    protected override Expression VisitUnary( UnaryExpression node ) =>
        node.NodeType == ExpressionType.Quote && !_isQuoted ? Quoted.Visit( node )! : base.VisitUnary( node );

    protected override Expression VisitBinary( BinaryExpression node ) =>
        node.Conversion != null && !_isQuoted ? Visit( ConversionInliner.Inline( node ) )! : base.VisitBinary( node );

    // A custom expression can reduce to a catch clause

    protected override CatchBlock VisitCatchBlock( CatchBlock node ) =>
        _isQuoted ? base.VisitCatchBlock( node ) : FilterMethod.Separate( base.VisitCatchBlock( node ) );

    protected override Expression VisitExtension( Expression node )
    {
        // A coroutine block is lowered as a whole, and its reduction depends on the compiler
        // that asks for it. Capture analysis treats it as a boundary, so it stays as it is. So
        // does a dynamic expression, which the lowerer rejects by its node type.

        if ( node is ICoroutineBoundary || node.NodeType != ExpressionType.Extension )
            return node;

        return node.CanReduce
            ? ConstantBranchEliminator.Retype( Visit( node.Reduce() )!, node.Type )
            : base.VisitExtension( node );
    }
}
