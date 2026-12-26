using System.Linq.Expressions;
using Hyperbee.Expressions.CompilerServices;

namespace Hyperbee.Expressions.Compiler.Lowering;

/// <summary>
/// Replaces every custom expression with what it reduces to.
/// </summary>
/// <remarks>
/// A custom expression can declare variables that only its reduced form shows. For, ForEach
/// and Using all do. Capture analysis has to see those declarations, or it takes the variable
/// for one that is not shared and a nested lambda gets a copy that is never assigned.
///
/// The tree is reduced once and then both analyzed and lowered, rather than reduced again by
/// each. A second reduction can declare new variable objects, which the first knows nothing of.
/// </remarks>
internal sealed class ExtensionReducer : ExpressionVisitor
{
    private static readonly ExtensionReducer Instance = new();

    // Stateless, so one shared instance is safe across threads
    private ExtensionReducer()
    {
    }

    public static T Reduce<T>( T node ) where T : Expression => (T) Instance.Visit( node )!;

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
