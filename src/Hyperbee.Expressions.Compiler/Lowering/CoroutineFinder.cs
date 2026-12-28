using System.Linq.Expressions;
using Hyperbee.Expressions.Compiler.Internal;
using Hyperbee.Expressions.CompilerServices;

namespace Hyperbee.Expressions.Compiler.Lowering;

/// <summary>
/// Runs <see cref="CoroutineClosureRewriter"/> when a tree has a coroutine block, which is all it changes.
/// </summary>
/// <remarks>
/// The rewriter belongs to another package and recurses without a check, so a deep tree gets a stack
/// that is large enough for it.
/// </remarks>
internal sealed class CoroutineFinder : DeepVisitor
{
    // A guess that errs high: the rewriter uses a few hundred bytes for each level

    private const int StackPerLevel = 2048;
    private const int SafeDepth = 400;
    private const int LargestStack = 1024 * 1024 * 1024;

    private int _depth;
    private int _deepest;
    private bool _found;

    private CoroutineFinder()
    {
    }

    public static LambdaExpression Rewrite( LambdaExpression lambda )
    {
        var finder = new CoroutineFinder();
        finder.Visit( lambda );

        if ( !finder._found )
            return lambda;

        if ( finder._deepest < SafeDepth )
            return CoroutineClosureRewriter.Rewrite( lambda );

        var stackSize = Math.Clamp( finder._deepest * (long) StackPerLevel, 16 * 1024 * 1024, LargestStack );
        return StackGuard.Run( () => CoroutineClosureRewriter.Rewrite( lambda ), (int) stackSize );
    }

    public override Expression? Visit( Expression? node )
    {
        _deepest = Math.Max( _deepest, ++_depth );
        base.Visit( node );
        _depth--;

        return node;
    }

    protected override Expression VisitExtension( Expression node )
    {
        if ( node is not ICoroutineBoundary )
            return base.VisitExtension( node );

        _found = true;
        return node;
    }
}
