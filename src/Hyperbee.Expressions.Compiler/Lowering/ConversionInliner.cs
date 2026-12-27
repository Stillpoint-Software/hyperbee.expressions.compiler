using System.Linq.Expressions;
using static System.Linq.Expressions.Expression;

namespace Hyperbee.Expressions.Compiler.Lowering;

/// <summary>
/// Rewrites an operator that has a conversion lambda, so that the lambda is invoked in place.
/// </summary>
/// <remarks>
/// A <c>??</c> can have a conversion for its left side, and an operator that assigns can have one
/// for its result. An invoked lambda is inlined, so the conversion reads and writes the variables
/// around it directly. See <see cref="InvocationInliner"/>.
/// </remarks>
internal static class ConversionInliner
{
    public static Expression Inline( BinaryExpression node )
    {
        // An operator that assigns does this itself when it reduces

        if ( node.NodeType != ExpressionType.Coalesce )
            return node.Reduce();

        var left = Variable( node.Left.Type, "$left" );
        var conversion = node.Conversion!;
        var parameterType = conversion.Parameters[0].Type;

        // Only null is tested, because the type can have an operator that says otherwise

        Expression hasValue = Nullable.GetUnderlyingType( left.Type ) != null
            ? Property( left, "HasValue" )
            : ReferenceNotEqual( left, Constant( null, left.Type ) );

        return Block(
            [left],
            Assign( left, node.Left ),
            Condition(
                hasValue,
                Invoke( conversion, parameterType == left.Type ? left : Convert( left, parameterType ) ),
                node.Right,
                node.Type ) );
    }
}
