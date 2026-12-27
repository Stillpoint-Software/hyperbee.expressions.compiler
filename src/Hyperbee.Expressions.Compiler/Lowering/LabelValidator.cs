using System.Linq.Expressions;
using Hyperbee.Expressions.Compiler.Internal;
using Hyperbee.Expressions.CompilerServices;

namespace Hyperbee.Expressions.Compiler.Lowering;

/// <summary>
/// Refuses a jump that no program can make, such as one into a try or to a label that isn't there.
/// </summary>
/// <remarks>
/// The rules are those of .NET's own compiler, so a tree is refused or accepted the same way by both.
///
/// A jump can leave the expressions around it for a label that one of them defines. The same label can
/// then be defined again somewhere else. Any other jump goes across, to a place that is not around it.
/// That needs a label defined only once, with no value, and not inside a try or a larger expression.
///
/// The lowerer knows most jumps to be valid as it meets them, and only asks for this check for the rest.
/// </remarks>
internal sealed class LabelValidator : DeepVisitor
{
    private enum ScopeKind
    {
        // What a jump can enter
        Statement,
        Block,
        Switch,
        Lambda,

        // What it can't
        Expression,
        Try,
        Catch,
        Finally,
        Filter
    }

    private sealed class Scope( Scope? parent, ScopeKind kind )
    {
        private HashSet<LabelTarget>? _labels;

        public Scope? Parent { get; } = parent;
        public ScopeKind Kind { get; } = kind;
        public int Depth { get; } = parent == null ? 0 : parent.Depth + 1;

        public bool Defines( LabelTarget label ) => _labels != null && _labels.Contains( label );
        public void Define( LabelTarget label ) => ( _labels ??= [] ).Add( label );
    }

    private sealed class Uses
    {
        public List<Scope> Definitions { get; } = new( 1 );
        public List<Scope> Jumps { get; } = new( 1 );
        public bool IsJumpedAcross { get; set; }
    }

    private Dictionary<LabelTarget, Uses> _labels = [];
    private Scope _scope = new( null, ScopeKind.Lambda );

    private LabelValidator()
    {
    }

    /// <summary>
    /// Checks the labels and jumps of one method body. A nested lambda is a body of its own.
    /// </summary>
    public static void Validate( Expression body )
    {
        var validator = new LabelValidator();

        validator.Visit( body );
        validator.CheckAllDefined();
    }

    public override Expression? Visit( Expression? node )
    {
        if ( node == null )
            return null;

        var outer = _scope;

        Enter( node );
        base.Visit( node );
        _scope = outer;

        return node;
    }

    private void Push( ScopeKind kind ) => _scope = new Scope( _scope, kind );

    private void Enter( Expression node )
    {
        switch ( node )
        {
            // A label directly in a block belongs to the block or the switch, which has defined it already

            case LabelExpression label when _scope.Kind == ScopeKind.Block && ( _scope.Defines( label.Target ) || IsInSwitch( label.Target ) ):
                break;

            case BlockExpression block:
                Push( ScopeKind.Block );
                DefineLabelsOf( block );
                break;

            // The labels of each case belong to the switch, so that one case can jump to another

            case SwitchExpression choice:
                Push( ScopeKind.Switch );

                foreach ( var switchCase in choice.Cases )
                    DefineLabelsOf( switchCase.Body );

                DefineLabelsOf( choice.DefaultBody );
                break;

            case LabelExpression or ConditionalExpression or LoopExpression or GotoExpression:
            case UnaryExpression { NodeType: ExpressionType.Convert } when node.Type == typeof( void ):
                Push( ScopeKind.Statement );
                break;

            default:
                if ( _scope.Kind != ScopeKind.Expression )
                    Push( ScopeKind.Expression );
                break;
        }
    }

    private void DefineLabelsOf( Expression? node )
    {
        if ( node is not BlockExpression block )
            return;

        foreach ( var expression in block.Expressions )
        {
            if ( expression is LabelExpression label && !( _scope.Kind == ScopeKind.Block && IsInSwitch( label.Target ) ) )
                Define( label.Target );
        }
    }

    // Whether the block being visited is a case that has the label

    private bool IsInSwitch( LabelTarget label ) => _scope.Parent!.Kind == ScopeKind.Switch && _scope.Parent.Defines( label );

    protected override Expression VisitLabel( LabelExpression node )
    {
        // Its own scope is a statement unless the block around it has defined it

        if ( _scope.Kind == ScopeKind.Statement )
            Define( node.Target );

        Visit( node.DefaultValue );
        return node;
    }

    protected override Expression VisitLoop( LoopExpression node )
    {
        Push( ScopeKind.Statement );

        if ( node.BreakLabel != null )
            Define( node.BreakLabel );

        if ( node.ContinueLabel != null )
            Define( node.ContinueLabel );

        Visit( node.Body );
        return node;
    }

    protected override Expression VisitGoto( GotoExpression node )
    {
        var uses = UsesOf( node.Target );

        uses.Jumps.Add( _scope );

        if ( uses.Definitions.Count > 0 )
            CheckJump( node.Target, uses, _scope );

        Visit( node.Value );
        return node;
    }

    protected override Expression VisitTry( TryExpression node )
    {
        Push( ScopeKind.Try );

        var outer = _scope;

        Visit( node.Body );

        foreach ( var handler in node.Handlers )
        {
            VisitPart( ScopeKind.Filter, handler.Filter );
            VisitPart( ScopeKind.Catch, handler.Body );
        }

        VisitPart( ScopeKind.Finally, node.Finally ?? node.Fault );
        return node;

        void VisitPart( ScopeKind kind, Expression? part )
        {
            Push( kind );
            Visit( part );
            _scope = outer;
        }
    }

    protected override Expression VisitInvocation( InvocationExpression node )
    {
        if ( !InvocationInliner.CanInline( node, out var lambda ) )
            return base.VisitInvocation( node );

        foreach ( var argument in node.Arguments )
            Visit( argument );

        // The body runs in place, but it can't jump out, and its labels are its own

        var (labels, scope) = (_labels, _scope);
        (_labels, _scope) = ([], new Scope( null, ScopeKind.Lambda ));

        Visit( lambda!.Body );
        CheckAllDefined();

        (_labels, _scope) = (labels, scope);
        return node;
    }

    // These hold bodies of their own, or a tree that is only data

    protected override Expression VisitLambda<T>( Expression<T> node ) => node;

    protected override Expression VisitUnary( UnaryExpression node ) =>
        node.NodeType == ExpressionType.Quote ? node : base.VisitUnary( node );

    protected override Expression VisitExtension( Expression node ) =>
        node is ICoroutineBoundary ? node : base.VisitExtension( node );

    private Uses UsesOf( LabelTarget label )
    {
        if ( !_labels.TryGetValue( label, out var uses ) )
            _labels[label] = uses = new Uses();

        return uses;
    }

    private void Define( LabelTarget label )
    {
        for ( var scope = _scope; scope != null; scope = scope.Parent )
        {
            if ( scope.Defines( label ) )
                throw new InvalidOperationException( $"Label '{label.Name}' is already defined in this scope." );
        }

        var uses = UsesOf( label );

        uses.Definitions.Add( _scope );
        _scope.Define( label );

        if ( uses.Definitions.Count == 1 )
        {
            foreach ( var jump in uses.Jumps )
                CheckJump( label, uses, jump );
        }
        else if ( uses.IsJumpedAcross )
        {
            throw Ambiguous( label );
        }
    }

    private static void CheckJump( LabelTarget label, Uses uses, Scope from )
    {
        // Out, to a label that something around the jump defines

        for ( var scope = from; scope != null; scope = scope.Parent )
        {
            if ( uses.Definitions.Contains( scope ) )
                return;

            if ( scope.Kind is ScopeKind.Finally or ScopeKind.Filter )
                break;
        }

        // Or across

        uses.IsJumpedAcross = true;

        if ( label.Type != typeof( void ) )
            throw new InvalidOperationException( $"A jump to label '{label.Name}' carries a value, so it can't enter another block." );

        if ( uses.Definitions.Count > 1 )
            throw Ambiguous( label );

        var to = uses.Definitions[0];
        var common = CommonScope( from, to );

        for ( var scope = from; scope != common; scope = scope!.Parent )
        {
            if ( scope!.Kind == ScopeKind.Finally )
                throw new InvalidOperationException( "A jump can't leave a finally block." );

            if ( scope.Kind == ScopeKind.Filter )
                throw new InvalidOperationException( "A jump can't leave an exception filter." );
        }

        for ( var scope = to; scope != common; scope = scope!.Parent )
        {
            if ( scope!.Kind == ScopeKind.Expression )
                throw new InvalidOperationException( "A jump can't enter an expression. Only a statement can be jumped into." );

            if ( scope.Kind > ScopeKind.Expression )
                throw new InvalidOperationException( "A jump can't enter a try block." );
        }
    }

    private static Scope? CommonScope( Scope? left, Scope? right )
    {
        while ( left != right )
        {
            if ( left!.Depth >= right!.Depth )
                left = left.Parent;
            else
                right = right.Parent;
        }

        return left;
    }

    private void CheckAllDefined()
    {
        foreach ( var (label, uses) in _labels )
        {
            if ( uses.Definitions.Count == 0 )
                throw new InvalidOperationException( $"A jump goes to label '{label.Name}', which nothing defines." );
        }
    }

    private static InvalidOperationException Ambiguous( LabelTarget label ) =>
        new( $"A jump to label '{label.Name}' is ambiguous, because more than one place defines it." );
}
