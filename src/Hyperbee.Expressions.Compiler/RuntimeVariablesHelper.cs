using System.ComponentModel;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using Hyperbee.Expressions.Compiler.Lowering;

namespace Hyperbee.Expressions.Compiler;

/// <summary>
/// Provides an <see cref="IRuntimeVariables"/> implementation that wraps
/// an array of <see cref="IStrongBox"/> instances, giving live read/write
/// access to variables stored in StrongBox closures.
/// </summary>
/// <remarks>
/// Public because a method that is saved to a file calls it.
/// </remarks>
[EditorBrowsable( EditorBrowsableState.Never )]
public static class RuntimeVariablesHelper
{
    /// <summary>
    /// Creates an <see cref="IRuntimeVariables"/> from an array of strong boxes.
    /// Called at runtime by compiled RuntimeVariables expressions.
    /// </summary>
    public static IRuntimeVariables Create( IStrongBox[] boxes )
    {
        return new RuntimeVariablesList( boxes );
    }

    /// <summary>
    /// Creates an <see cref="IRuntimeVariables"/> for a node inside a nested lambda, where some
    /// of the variables belong to the enclosing one.
    /// </summary>
    /// <param name="boxes">The box of each captured variable, and null for one that is the lambda's own.</param>
    /// <param name="own">The lambda's own variables, in the order of the nulls.</param>
    public static IRuntimeVariables Merge( IStrongBox?[] boxes, IRuntimeVariables own )
    {
        var merged = new IStrongBox[boxes.Length];
        var next = 0;

        for ( var index = 0; index < boxes.Length; index++ )
            merged[index] = boxes[index] ?? new VariableBox( own, next++ );

        return new RuntimeVariablesList( merged );
    }

    /// <summary>
    /// Gives a quoted lambda the variables it shares with the code around it. Each becomes the
    /// field of its box, which is held by a constant.
    /// </summary>
    /// <param name="quoted">The lambda as it was written.</param>
    /// <param name="variables">The variables to replace.</param>
    /// <param name="boxes">The box of each variable, in the same order.</param>
    public static Expression ShareVariables( Expression quoted, ParameterExpression[] variables, IStrongBox[] boxes )
    {
        var replacements = new Dictionary<ParameterExpression, Expression>( variables.Length );

        for ( var index = 0; index < variables.Length; index++ )
            replacements[variables[index]] = Expression.Field( Expression.Constant( boxes[index] ), "Value" );

        return new QuoteRewriter( replacements ).Visit( quoted )!;
    }

    // In a nested lambda, a variable of the code around it is read through a parameter that holds its
    // box. The tree gets that box itself. The parameter never changes, so it can be read now, and the
    // tree then looks the same as it does without the nesting.

    private sealed class QuoteRewriter( Dictionary<ParameterExpression, Expression> replacements )
        : ExpressionLowerer.CaptureRewriter( replacements )
    {
        protected override Expression VisitParameter( ParameterExpression node )
        {
            var visited = base.VisitParameter( node );
            return visited != node && BoxDepth( node ) > 0 ? Read( visited ) : visited;
        }

        protected override Expression VisitMember( MemberExpression node )
        {
            var visited = base.VisitMember( node );
            return visited != node && BoxDepth( node ) > 0 ? Read( visited ) : visited;
        }

        private static Expression Read( Expression field ) =>
            field is MemberExpression { Expression: ConstantExpression { Value: IStrongBox box } }
                ? Expression.Constant( box.Value, field.Type )
                : field;

        // How many boxes deep the variable is from here

        private static int BoxDepth( Expression? node ) => node switch
        {
            ParameterExpression { Name: { } name } => ExpressionLowerer.ClosureDepth( name ),
            MemberExpression { Member.Name: "Value" } member => BoxDepth( member.Expression ) - 1,
            _ => 0
        };
    }

    private sealed class VariableBox( IRuntimeVariables variables, int index ) : IStrongBox
    {
        public object? Value
        {
            get => variables[index];
            set => variables[index] = value;
        }
    }

    private sealed class RuntimeVariablesList : IRuntimeVariables
    {
        private readonly IStrongBox[] _boxes;

        public RuntimeVariablesList( IStrongBox[] boxes )
        {
            _boxes = boxes;
        }

        public int Count => _boxes.Length;

        public object? this[int index]
        {
            get => _boxes[index].Value;
            set => _boxes[index].Value = value;
        }
    }
}
