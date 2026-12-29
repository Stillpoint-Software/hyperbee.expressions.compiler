using System.Linq.Expressions;

namespace Hyperbee.Expressions.Compiler.Tests.TestSupport;

/// <summary>
/// Moves each exception filter into a lambda. .NET's compiler refuses a try inside a filter, and this
/// is the same program in a form that it accepts.
/// </summary>
internal sealed class FilterMover : ExpressionVisitor
{
    protected override CatchBlock VisitCatchBlock( CatchBlock node )
    {
        var visited = base.VisitCatchBlock( node );

        return visited.Filter == null
            ? visited
            : visited.Update( visited.Variable, Expression.Call( Expression.Lambda<Func<bool>>( visited.Filter ), "Invoke", null ), visited.Body );
    }
}
