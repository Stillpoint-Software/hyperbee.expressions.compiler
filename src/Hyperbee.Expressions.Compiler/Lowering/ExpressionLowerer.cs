using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Hyperbee.Expressions.Compiler.Internal;
using Hyperbee.Expressions.Compiler.IR;
using Hyperbee.Expressions.CompilerServices;

namespace Hyperbee.Expressions.Compiler.Lowering;

/// <summary>Emits the body of a nested lambda as a static method, and returns the method.</summary>
internal delegate MethodInfo NestedMethodFactory( IReadOnlyList<ParameterExpression> parameters, Expression body, Type returnType );

/// <summary>
/// Lowers a System.Linq.Expressions expression tree into flat IR instructions.
/// Single traversal. Handles constants, parameters, binary/unary, conversions,
/// method calls, conditionals, blocks, assignments, member access, new objects,
/// try/catch/finally/throw/goto/label, and nested lambdas with closures.
/// </summary>
public class ExpressionLowerer
{
    private readonly IRBuilder _ir;
    private readonly Dictionary<ParameterExpression, int> _parameterMap = new( 4 );
    private readonly HashSet<ParameterExpression>? _capturedVariables;
    private readonly Func<LambdaExpression, Delegate>? _nestedCompiler;
    private readonly NestedMethodFactory? _nestedMethods;

    // Lazy-initialized maps: avoid allocation overhead for simple expressions
    private Dictionary<ParameterExpression, int>? _localMap;
    private Dictionary<LabelTarget, (int Label, bool IsMarked)>? _labelMap;
    private Dictionary<LabelTarget, int>? _labelValueLocalMap;
    private Dictionary<ParameterExpression, int>? _strongBoxLocalMap;
    private Dictionary<LambdaExpression, ClosureInfo>? _closureInfoMap;

    private int _argOffset;
    private bool _discardResult;

    // The labels that something around the expression being lowered defines, innermost last. A null
    // is where a finally or a filter starts, which no jump can leave.

    private List<LabelTarget?>? _openLabels;

    // True once there is a jump or a label that isn't obviously valid. A jump out to an open label is.

    private bool _hasUnusualJump;
    private LabelExpression? _blockLabel;

    // How many expressions are being lowered, each inside the one before

    private int _depth;

    // True while the expression being lowered may have values beneath it on the evaluation
    // stack, such as the left side of an addition while the right side is lowered.

    private bool _stackMayHoldValues;

    // Counts the expressions that need an empty stack: a try, and a jump.

    private int _emptyStackCount;

    // The exception-handling regions enclosing the expression being lowered, innermost
    // last. Only a rethrow reads this, so the list is created on first use.

    private List<RegionKind>? _regionStack;

    private enum RegionKind
    {
        Try,
        Catch,
        Filter,
        Finally,
        Fault
    }

    private void PushRegion( RegionKind kind )
    {
        ( _regionStack ??= new( 4 ) ).Add( kind );

        if ( kind > RegionKind.Catch && _openLabels is { Count: > 0 } )
            _openLabels.Add( null );
    }

    private void PopRegion()
    {
        if ( _regionStack![^1] > RegionKind.Catch && _openLabels is { Count: > 0 } )
            CloseLabels( _openLabels.Count - 1 );

        _regionStack.RemoveAt( _regionStack.Count - 1 );
    }

    // `rethrow` is only legal in the body of a catch handler (ECMA-335 III.4.24). Walking
    // out, a catch makes it legal and a finally or fault makes it illegal, because those
    // run outside the handler that holds the exception -- C# rejects the finally case
    // outright as CS0724. A try is transparent: a rethrow nested in a try inside a catch
    // still belongs to that catch.
    //
    // A filter counts as legal. It is not a handler body, but a filter belongs to its
    // catch clause and the system compiler permits a rethrow there, where it resolves to
    // the CLR rule that a filter which throws declines the handler. Rejecting it would
    // refuse a tree the reference compiler accepts and no runtime rejects.
    //
    // This mirrors LambdaCompiler.CheckRethrow, so a malformed tree is refused the same
    // way whichever compiler is used.

    private bool InsideCatchHandler()
    {
        if ( _regionStack == null )
            return false;

        for ( var index = _regionStack.Count - 1; index >= 0; index-- )
        {
            switch ( _regionStack[index] )
            {
                case RegionKind.Catch:
                case RegionKind.Filter:
                    return true;

                case RegionKind.Finally:
                case RegionKind.Fault:
                    return false;
            }
        }

        return false;
    }

    /// <summary>
    /// Creates a new expression lowerer targeting the given IR builder.
    /// </summary>
    public ExpressionLowerer( IRBuilder ir )
        : this( ir, null, nestedCompiler: null )
    {
    }

    /// <summary>
    /// Creates a new expression lowerer targeting the given IR builder,
    /// with a set of captured variables that need StrongBox wrapping.
    /// </summary>
    public ExpressionLowerer( IRBuilder ir, HashSet<ParameterExpression>? capturedVariables )
        : this( ir, capturedVariables, nestedCompiler: null )
    {
    }

    /// <summary>
    /// Creates a new expression lowerer targeting the given IR builder,
    /// with a set of captured variables that need StrongBox wrapping,
    /// and an optional nested compiler for compiling nested lambdas.
    /// When <paramref name="nestedCompiler"/> is null, <see cref="LambdaExpression.Compile()"/> is used.
    /// </summary>
    public ExpressionLowerer( IRBuilder ir, HashSet<ParameterExpression>? capturedVariables, Func<LambdaExpression, Delegate>? nestedCompiler )
    {
        _ir = ir;
        _capturedVariables = capturedVariables;
        _nestedCompiler = nestedCompiler;
    }

    /// <summary>
    /// Creates a lowerer for a method that has no constants array. Nested lambdas become
    /// methods through <paramref name="nestedMethods"/>, and every constant has to be one
    /// that IL can create.
    /// </summary>
    internal ExpressionLowerer( IRBuilder ir, HashSet<ParameterExpression>? capturedVariables, NestedMethodFactory nestedMethods )
        : this( ir, capturedVariables )
    {
        _nestedMethods = nestedMethods;
    }

    /// <summary>
    /// Lower a lambda expression into the IR builder.
    /// </summary>
    public void Lower( LambdaExpression lambda, int argOffset )
    {
        Lower( lambda.Parameters, lambda.Body, lambda.ReturnType, argOffset );
    }

    /// <summary>
    /// Lower a method body into the IR builder. Takes the shape of a lambda rather than a
    /// <see cref="LambdaExpression"/>, because a body emitted into a type still under
    /// construction cannot form a delegate type over that type.
    /// </summary>
    public void Lower( IReadOnlyList<ParameterExpression> parameters, Expression body, Type returnType, int argOffset )
    {
        _argOffset = argOffset;
        _ir.SetParameters( parameters, argOffset );

        for ( var i = 0; i < parameters.Count; i++ )
        {
            var param = parameters[i];
            _parameterMap[param] = i + _argOffset;

            // If this parameter is captured (e.g. by RuntimeVariables or a nested lambda),
            // it needs StrongBox wrapping. Load the arg value and store it into a StrongBox local.
            if ( IsCaptured( param ) )
            {
                var strongBoxType = StrongBoxType( param.Type );
                var boxLocal = _ir.DeclareLocal( strongBoxType, $"$box_{param.Name}" );
                _strongBoxLocalMap ??= new( 2 );
                _strongBoxLocalMap[param] = boxLocal;

                // Emit: box = new StrongBox<T>(argValue)
                var ctor = strongBoxType.GetConstructor( strongBoxType.GetGenericArguments() )!;
                _ir.Emit( IROp.LoadArg, i + _argOffset );
                _ir.Emit( IROp.NewObj, _ir.AddOperand( ctor ) );
                _ir.Emit( IROp.StoreLocal, boxLocal );
            }
        }

        var isVoidLambda = returnType == typeof( void );
        var bodyIsAssign = body.NodeType == ExpressionType.Assign;

        // For void lambdas with a direct Assign body, suppress the result so the
        // Assign doesn't Dup+leave a value on the stack before Ret.
        if ( isVoidLambda && bodyIsAssign )
            _discardResult = true;

        LowerExpression( body );
        _discardResult = false;

        // If a void lambda's non-Assign body produced a value, discard it.
        if ( isVoidLambda && body.Type != typeof( void ) && !bodyIsAssign )
            _ir.Emit( IROp.Pop );

        _ir.Emit( IROp.Ret );

        if ( _hasUnusualJump )
            LabelValidator.Validate( body );
    }

    // A generic type over a type that is still being built has no members to look up, so a
    // state machine is shared as an object. Only a parameter can have such a type.

    private static Type StrongBoxType( Type type ) =>
        typeof( StrongBox<> ).MakeGenericType( type is TypeBuilder ? typeof( object ) : type );

    private bool IsCaptured( ParameterExpression variable )
    {
        return _capturedVariables != null && _capturedVariables.Contains( variable );
    }

    // Variable bindings are kept in flat maps, so a declaration in a nested scope would
    // otherwise replace an outer binding of the same ParameterExpression instead of
    // shadowing it -- and stay replaced after the scope ends. Declaring scopes save the
    // outer binding and restore it on exit.

    // One stack for the whole compilation rather than an array per scope, so a block that
    // declares variables costs no allocation of its own.

    private List<(ParameterExpression Variable, int? Local, int? Box)>? _scopeStack;

    private int PushScope( IReadOnlyList<ParameterExpression> variables )
    {
        var mark = _scopeStack?.Count ?? 0;

        // Only a declaration that hides something needs recording: an existing binding to
        // restore, or an argument slot the declaration shadows and must stop shadowing on
        // exit. A block declaring fresh variables records nothing and allocates nothing.

        for ( var index = 0; index < variables.Count; index++ )
        {
            var variable = variables[index];

            var local = 0;
            var box = 0;

            var hasLocal = _localMap != null && _localMap.TryGetValue( variable, out local );
            var hasBox = _strongBoxLocalMap != null && _strongBoxLocalMap.TryGetValue( variable, out box );

            if ( !hasLocal && !hasBox && !_parameterMap.ContainsKey( variable ) )
                continue;

            ( _scopeStack ??= new( 4 ) ).Add( (
                variable,
                hasLocal ? local : null,
                hasBox ? box : null
            ) );
        }

        return mark;
    }

    private void PopScope( int mark, IReadOnlyList<ParameterExpression> variables )
    {
        // Out of scope, a variable is one that nothing declares

        for ( var index = 0; index < variables.Count; index++ )
        {
            _localMap?.Remove( variables[index] );
            _strongBoxLocalMap?.Remove( variables[index] );
        }

        if ( _scopeStack == null )
            return;

        for ( var index = _scopeStack.Count - 1; index >= mark; index-- )
        {
            var (variable, local, box) = _scopeStack[index];

            if ( local is { } localIndex )
                _localMap![variable] = localIndex;

            if ( box is { } boxIndex )
                _strongBoxLocalMap![variable] = boxIndex;
        }

        _scopeStack.RemoveRange( mark, _scopeStack.Count - mark );
    }

    private void LowerExpression( Expression? node )
    {
        if ( node == null )
            return;

        // There is always room for a few more levels, so only each eighth one has to check. It has to
        // go by the level: a count of the expressions could reach eight at the same leaf each time,
        // and never on the way down.

        if ( ( ++_depth & 7 ) == 0 && !StackGuard.HasRoom )
            LowerOnNewStack( node );
        else
            LowerHere( node );

        _depth--;
    }

    private void LowerHere( Expression node )
    {
        // An exception block has to be entered with an empty stack, and leaving one empties
        // the stack. A jump needs the same depth at both ends. So when either sits inside a
        // larger expression, whatever that expression has already pushed is moved to
        // temporaries first and put back afterwards.
        //
        // Only the statement-like nodes below can hold a label, so spilling around those as
        // well guarantees that every label is reached with an empty stack.
        //
        // The lowerer knows where the stack might hold something, but not what. It leaves
        // markers there, and StackSpillPass turns them into the loads and stores. A body
        // whose try blocks and jumps are all in statement position gets no markers.

        var mayHoldValues = _stackMayHoldValues;

        switch ( node.NodeType )
        {
            case ExpressionType.Try:
                _emptyStackCount++;

                if ( mayHoldValues )
                    _ir.Emit( IROp.SpillStack );

                _stackMayHoldValues = false;
                LowerNode( node );
                _stackMayHoldValues = mayHoldValues;

                if ( mayHoldValues )
                    _ir.Emit( IROp.RestoreStack );
                break;

            case ExpressionType.Block:
            case ExpressionType.Conditional:
            case ExpressionType.Label:
            case ExpressionType.Loop:
            case ExpressionType.Switch:
                var start = _ir.Instructions.Count;
                var emptyStackCount = _emptyStackCount;

                LowerNode( node );

                if ( mayHoldValues && _emptyStackCount != emptyStackCount )
                {
                    _ir.InsertAt( start, new IRInstruction( IROp.SpillStack ) );
                    _ir.Emit( IROp.RestoreStack );
                }
                break;

            case ExpressionType.Goto:
                _emptyStackCount++;
                LowerNode( node );
                break;

            case ExpressionType.Extension:
                LowerNode( node );
                break;

            default:
                _stackMayHoldValues = true;
                LowerNode( node );
                _stackMayHoldValues = mayHoldValues;
                break;
        }
    }

    // Apart from LowerExpression, which would otherwise allocate for the lambda at every node

    private void LowerOnNewStack( Expression node ) => StackGuard.Run( () => LowerHere( node ) );

    private void LowerNode( Expression node )
    {
        switch ( node.NodeType )
        {
            case ExpressionType.Constant:
                LowerConstant( (ConstantExpression) node );
                break;

            case ExpressionType.Parameter:
                LowerParameter( (ParameterExpression) node );
                break;

            // Binary arithmetic
            case ExpressionType.Add:
            case ExpressionType.AddChecked:
            case ExpressionType.Subtract:
            case ExpressionType.SubtractChecked:
            case ExpressionType.Multiply:
            case ExpressionType.MultiplyChecked:
            case ExpressionType.Divide:
            case ExpressionType.Modulo:
            // Binary bitwise
            case ExpressionType.And:
            case ExpressionType.Or:
            case ExpressionType.ExclusiveOr:
            case ExpressionType.LeftShift:
            case ExpressionType.RightShift:
            // Binary comparison
            case ExpressionType.Equal:
            case ExpressionType.NotEqual:
            case ExpressionType.LessThan:
            case ExpressionType.GreaterThan:
            case ExpressionType.LessThanOrEqual:
            case ExpressionType.GreaterThanOrEqual:
                LowerBinary( (BinaryExpression) node );
                break;

            // Short-circuit logical
            case ExpressionType.AndAlso:
                LowerAndAlso( (BinaryExpression) node );
                break;

            case ExpressionType.OrElse:
                LowerOrElse( (BinaryExpression) node );
                break;

            // Unary
            case ExpressionType.Negate:
            case ExpressionType.NegateChecked:
            case ExpressionType.Not:
            case ExpressionType.OnesComplement:
            case ExpressionType.UnaryPlus:
            case ExpressionType.Increment:
            case ExpressionType.Decrement:
            case ExpressionType.IsTrue:
            case ExpressionType.IsFalse:
                LowerUnary( (UnaryExpression) node );
                break;

            // Conversions
            case ExpressionType.Convert:
            case ExpressionType.ConvertChecked:
                LowerConvert( (UnaryExpression) node );
                break;

            case ExpressionType.TypeAs:
                LowerTypeAs( (UnaryExpression) node );
                break;

            case ExpressionType.TypeIs:
                LowerTypeIs( (TypeBinaryExpression) node );
                break;

            // Method call
            case ExpressionType.Call:
                LowerMethodCall( (MethodCallExpression) node );
                break;

            // Conditional
            case ExpressionType.Conditional:
                LowerConditional( (ConditionalExpression) node );
                break;

            // Member access
            case ExpressionType.MemberAccess:
                LowerMemberAccess( (MemberExpression) node );
                break;

            // New object
            case ExpressionType.New:
                LowerNewObject( (NewExpression) node );
                break;

            // Block
            case ExpressionType.Block:
                LowerBlock( (BlockExpression) node );
                break;

            // Assignment
            case ExpressionType.Assign:
                LowerAssign( (BinaryExpression) node );
                break;

            // Default
            case ExpressionType.Default:
                LowerDefault( (DefaultExpression) node );
                break;

            // Exception handling
            case ExpressionType.Try:
                LowerTryCatch( (TryExpression) node );
                break;

            case ExpressionType.Throw:
                LowerThrow( (UnaryExpression) node );
                break;

            // Goto / Label
            case ExpressionType.Goto:
                LowerGoto( (GotoExpression) node );
                break;

            case ExpressionType.Label:
                LowerLabel( (LabelExpression) node );
                break;

            // Lambda (nested)
            case ExpressionType.Lambda:
                LowerNestedLambda( (LambdaExpression) node );
                break;

            // Invoke (delegate invocation)
            case ExpressionType.Invoke:
                LowerInvoke( (InvocationExpression) node );
                break;

            // Loop
            case ExpressionType.Loop:
                LowerLoop( (LoopExpression) node );
                break;

            // Switch
            case ExpressionType.Switch:
                LowerSwitch( (SwitchExpression) node );
                break;

            // Array operations
            case ExpressionType.NewArrayInit:
                LowerNewArrayInit( (NewArrayExpression) node );
                break;

            case ExpressionType.NewArrayBounds:
                LowerNewArrayBounds( (NewArrayExpression) node );
                break;

            case ExpressionType.ArrayIndex:
                LowerArrayIndex( (BinaryExpression) node );
                break;

            case ExpressionType.ArrayLength:
                LowerArrayLength( (UnaryExpression) node );
                break;

            // Index (indexer property or array access)
            case ExpressionType.Index:
                LowerIndex( (IndexExpression) node );
                break;

            // Collection initializers
            case ExpressionType.ListInit:
                LowerListInit( (ListInitExpression) node );
                break;

            case ExpressionType.MemberInit:
                LowerMemberInit( (MemberInitExpression) node );
                break;

            // Null coalescing
            case ExpressionType.Coalesce:
                LowerCoalesce( (BinaryExpression) node );
                break;

            // Type equality (exact match)
            case ExpressionType.TypeEqual:
                LowerTypeEqual( (TypeBinaryExpression) node );
                break;

            // Quote (expression as data)
            case ExpressionType.Quote:
                LowerQuote( (UnaryExpression) node );
                break;

            // Power (Math.Pow)
            case ExpressionType.Power:
                LowerPower( (BinaryExpression) node );
                break;

            // Unbox
            case ExpressionType.Unbox:
                LowerUnbox( (UnaryExpression) node );
                break;

            // DebugInfo (no-op)
            case ExpressionType.DebugInfo:
                break;

            // RuntimeVariables
            case ExpressionType.RuntimeVariables:
                LowerRuntimeVariables( (RuntimeVariablesExpression) node );
                break;

            default:
                if ( node is InlinedBody inlined )
                {
                    LowerInlinedBody( inlined.Body );
                }
                else if ( node.CanReduce )
                {
                    LowerExpression( node.Reduce() );
                }
                else
                {
                    throw new NotSupportedException(
                        $"Expression type {node.NodeType} is not supported." );
                }
                break;
        }
    }

    private void LowerConstant( ConstantExpression node )
    {
        if ( node.Value == null )
        {
            // Nullable<T> null constant → push default(Nullable<T>) (a zero-initialized struct), not ldnull.
            // ldnull produces an object ref; stelem and other value-type ops expect a struct on the stack.
            // CLR zeroes locals on declaration, so a fresh temp local already holds default(Nullable<T>).
            if ( Nullable.GetUnderlyingType( node.Type ) != null )
            {
                var tempLocal = _ir.DeclareLocal( node.Type, "$nullableDefault" );
                _ir.Emit( IROp.LoadLocal, tempLocal );
                return;
            }

            _ir.Emit( IROp.LoadNull );
            return;
        }

        // Expression.Constant(42, typeof(int?)) has Value=42 (int) but Type=int?.
        // We must push the underlying value then wrap it in Nullable<T>.
        var underlyingType = Nullable.GetUnderlyingType( node.Type );
        if ( underlyingType != null )
        {
            LowerConstant( Expression.Constant( node.Value, underlyingType ) );
            var ctor = node.Type.GetConstructor( [underlyingType] )!;
            _ir.Emit( IROp.NewObj, _ir.AddOperand( ctor ) );
            return;
        }

        // Expression.Constant(42, typeof(object)) has to leave a reference, and the same one each
        // time, so the constants array holds it. A method on its own has no such array, so there
        // a primitive is embedded as its bare value and boxed.
        if ( _nestedMethods != null && !node.Type.IsValueType && node.Value.GetType().IsPrimitive )
        {
            var valueType = node.Value.GetType();
            _ir.EmitLoadConst( node.Value, valueType );
            _ir.Emit( IROp.Box, _ir.AddOperand( valueType ) );
            return;
        }

        if ( _nestedMethods != null && !node.Value.GetType().IsPrimitive && node.Value is not string )
        {
            LowerRecreatedConstant( node );
            return;
        }

        _ir.EmitLoadConst( node.Value, node.Type );
    }

    // A method on its own has no constants array, so a value that IL can't hold directly has
    // to be made again when the method runs.

    private void LowerRecreatedConstant( ConstantExpression node )
    {
        Expression value;

        switch ( node.Value )
        {
            case Enum enumValue:
                var underlying = Enum.GetUnderlyingType( enumValue.GetType() );
                value = Expression.Convert(
                    Expression.Constant( Convert.ChangeType( enumValue, underlying, CultureInfo.InvariantCulture ), underlying ),
                    enumValue.GetType() );
                break;

            case decimal number:
                var bits = decimal.GetBits( number );
                value = Expression.New(
                    typeof( decimal ).GetConstructor( [typeof( int ), typeof( int ), typeof( int ), typeof( bool ), typeof( byte )] )!,
                    Expression.Constant( bits[0] ),
                    Expression.Constant( bits[1] ),
                    Expression.Constant( bits[2] ),
                    Expression.Constant( bits[3] < 0 ),
                    Expression.Constant( (byte) ( bits[3] >> 16 ) ) );
                break;

            case DateTime date:
                value = Expression.New(
                    typeof( DateTime ).GetConstructor( [typeof( long ), typeof( DateTimeKind )] )!,
                    Expression.Constant( date.Ticks ),
                    Expression.Constant( date.Kind ) );
                break;

            case DateTimeOffset date:
                value = Expression.New(
                    typeof( DateTimeOffset ).GetConstructor( [typeof( long ), typeof( TimeSpan )] )!,
                    Expression.Constant( date.Ticks ),
                    Expression.Constant( date.Offset ) );
                break;

            case TimeSpan time:
                value = Expression.New( typeof( TimeSpan ).GetConstructor( [typeof( long )] )!, Expression.Constant( time.Ticks ) );
                break;

            case Guid guid:
                value = Expression.New( typeof( Guid ).GetConstructor( [typeof( string )] )!, Expression.Constant( guid.ToString() ) );
                break;

            case Type type:
                _ir.Emit( IROp.LoadToken, _ir.AddOperand( type ) );
                _ir.Emit( IROp.Call, _ir.AddOperand( typeof( Type ).GetMethod( nameof( Type.GetTypeFromHandle ) )! ) );
                return;

            case IRecreatableConstant recreatable:
                value = recreatable.ToExpression();
                break;

            case CallSite:
                throw new NotSupportedException( "A dynamic expression can't be written to a method. Use Compile() for in-memory compilation." );

            default:
                throw new NotSupportedException(
                    $"A constant of type {node.Value!.GetType()} can't be written to a method. " +
                    "Pass the value as a parameter, or use Compile() for in-memory compilation." );
        }

        LowerExpression( node.Type.IsAssignableFrom( value.Type ) && value.Type.IsValueType == node.Type.IsValueType
            ? value
            : Expression.Convert( value, node.Type ) );
    }

    private void LowerParameter( ParameterExpression node )
    {
        // Captured variable -- load through StrongBox<T>.Value
        if ( IsCaptured( node ) && _strongBoxLocalMap?.ContainsKey( node ) == true )
        {
            EmitLoadCapturedValue( node );
            return;
        }

        // Innermost scope wins: a block declaration shadows a parameter of the same
        // instance. Stores resolve in the same order (see LowerAssign), so reads and
        // writes have to agree on which one that is.

        if ( _localMap != null && _localMap.TryGetValue( node, out var localIndex ) )
        {
            _ir.Emit( IROp.LoadLocal, localIndex );
        }
        else if ( _parameterMap.TryGetValue( node, out var argIndex ) )
        {
            _ir.Emit( IROp.LoadArg, argIndex );

            if ( node.IsByRef ) // the argument is a pointer to the value
                _ir.Emit( IROp.LoadObject, _ir.AddOperand( node.Type ) );
        }
        else
        {
            throw NotDeclared( node );
        }
    }

    private static InvalidOperationException NotDeclared( ParameterExpression variable ) =>
        new( $"Variable '{variable.Name}' of type '{variable.Type}' is used where nothing declares it." );

    // The box that a captured variable lives in

    private int BoxOf( ParameterExpression variable ) =>
        _strongBoxLocalMap != null && _strongBoxLocalMap.TryGetValue( variable, out var box ) ? box : throw NotDeclared( variable );

    private void LowerBinary( BinaryExpression node )
    {
        if ( node.Method == null && node.NodeType is ExpressionType.Equal or ExpressionType.NotEqual && TryLowerNullEquality( node ) )
            return;

        if ( node.Method == null && node.NodeType is ExpressionType.LeftShift or ExpressionType.RightShift && TryLowerMixedShift( node ) )
            return;

        // Check for lifted nullable operations first.
        // When IsLifted is true, even if node.Method is set (e.g. decimal operators, Math.Pow),
        // the operands are nullable and we must use the lifted null-propagation path.
        // A method that takes the nullables themselves is not lifted, and is called as it is.
        var leftUnderlying = Nullable.GetUnderlyingType( node.Left.Type );

        if ( leftUnderlying != null && ( node.IsLifted || node.Method == null ) )
        {
            LowerLiftedBinary( node, leftUnderlying );
            return;
        }

        // Non-lifted operator overload -- emit as direct method call
        if ( node.Method != null )
        {
            LowerOperator( node.Method, node.Left, node.Right );
            return;
        }

        LowerExpression( node.Left );
        LowerExpression( node.Right );
        EmitBinaryOp( node.NodeType, node.Left.Type );
    }

    /// <summary>
    /// Compares a nullable with a null constant by asking whether it has a value. Its type needs
    /// no equality operator for that, and the constant may have another type.
    /// </summary>
    private bool TryLowerNullEquality( BinaryExpression node )
    {
        var operand = IsNull( node.Right ) ? node.Left : IsNull( node.Left ) ? node.Right : null;

        if ( operand == null || IsNull( operand ) || Nullable.GetUnderlyingType( operand.Type ) == null )
            return false;

        LowerExpression( operand );

        if ( node.IsLiftedToNull )
        {
            _ir.Emit( IROp.Pop );
            LowerDefault( Expression.Default( node.Type ) );
            return true;
        }

        var local = _ir.DeclareLocal( operand.Type, "$nullable" );

        _ir.Emit( IROp.StoreLocal, local );
        _ir.Emit( IROp.LoadAddress, local );
        _ir.Emit( IROp.Call, _ir.AddOperand( operand.Type.GetProperty( "HasValue" )!.GetGetMethod()! ) );

        if ( node.NodeType == ExpressionType.Equal )
        {
            _ir.EmitLoadConst( 0 );
            _ir.Emit( IROp.Ceq );
        }

        return true;

        static bool IsNull( Expression expression ) => expression is ConstantExpression { Value: null };
    }

    /// <summary>
    /// Lowers a shift where only the value or only the count is nullable, as if both were.
    /// </summary>
    private bool TryLowerMixedShift( BinaryExpression node )
    {
        var leftIsNullable = Nullable.GetUnderlyingType( node.Left.Type ) != null;

        if ( leftIsNullable == ( Nullable.GetUnderlyingType( node.Right.Type ) != null ) )
            return false;

        var left = leftIsNullable ? node.Left : Expression.Convert( node.Left, node.Type );
        var right = leftIsNullable ? Expression.Convert( node.Right, typeof( int? ) ) : node.Right;

        LowerExpression( Expression.MakeBinary( node.NodeType, left, right ) );
        return true;
    }

    /// <summary>
    /// Calls the method of an operator, which can take its operands by reference.
    /// </summary>
    private void LowerOperator( MethodInfo method, params Expression[] operands )
    {
        var writeBacks = LowerArguments( method.GetParameters(), operands );

        _ir.Emit( IROp.Call, _ir.AddOperand( method ) );
        WriteBack( writeBacks );
    }

    /// <summary>
    /// Puts the operand on the stack in the form that the operator's method takes. One that is passed by
    /// reference is copied to a local, because a value from inside a nullable has no place of its own.
    /// </summary>
    private void EmitOperand( MethodInfo? method, int index, Type type )
    {
        if ( method == null || !method.GetParameters()[index].ParameterType.IsByRef )
            return;

        var temp = _ir.DeclareLocal( type, "$operand" );
        _ir.Emit( IROp.StoreLocal, temp );
        _ir.Emit( IROp.LoadAddress, temp );
    }

    /// <summary>
    /// Cuts a result to the size of its type, because the stack calculates in 32 bits.
    /// </summary>
    private void EmitCut( Type type )
    {
        if ( type == typeof( byte ) || type == typeof( sbyte ) || type == typeof( short ) || type == typeof( ushort ) )
            _ir.Emit( IROp.Convert, _ir.AddOperand( type ) );
    }

    private void EmitBinaryOp( ExpressionType nodeType, Type leftType )
    {
        switch ( nodeType )
        {
            case ExpressionType.Add:
                _ir.Emit( IROp.Add );
                EmitCut( leftType );
                break;
            case ExpressionType.AddChecked:
                _ir.Emit( IsUnsigned( leftType ) ? IROp.AddCheckedUn : IROp.AddChecked );
                EmitSmallCheck( leftType );
                break;
            case ExpressionType.Subtract:
                _ir.Emit( IROp.Sub );
                EmitCut( leftType );
                break;
            case ExpressionType.SubtractChecked:
                _ir.Emit( IsUnsigned( leftType ) ? IROp.SubCheckedUn : IROp.SubChecked );
                EmitSmallCheck( leftType );
                break;
            case ExpressionType.Multiply:
                _ir.Emit( IROp.Mul );
                EmitCut( leftType );
                break;
            case ExpressionType.MultiplyChecked:
                _ir.Emit( IsUnsigned( leftType ) ? IROp.MulCheckedUn : IROp.MulChecked );
                EmitSmallCheck( leftType );
                break;
            case ExpressionType.Divide:
                _ir.Emit( IsUnsigned( leftType ) ? IROp.DivUn : IROp.Div );
                EmitCut( leftType ); // the lowest value divided by -1
                break;
            case ExpressionType.Modulo:
                _ir.Emit( IsUnsigned( leftType ) ? IROp.RemUn : IROp.Rem );
                break;
            case ExpressionType.And:
                _ir.Emit( IROp.And );
                break;
            case ExpressionType.Or:
                _ir.Emit( IROp.Or );
                break;
            case ExpressionType.ExclusiveOr:
                _ir.Emit( IROp.Xor );
                break;
            case ExpressionType.LeftShift:
                _ir.Emit( IROp.LeftShift );
                EmitCut( leftType );
                break;
            case ExpressionType.RightShift:
                _ir.Emit( IsUnsigned( leftType ) ? IROp.RightShiftUn : IROp.RightShift );
                break;
            case ExpressionType.Equal:
                _ir.Emit( IROp.Ceq );
                break;
            case ExpressionType.NotEqual:
                // ceq + ldc.i4.0 + ceq (negate equality)
                _ir.Emit( IROp.Ceq );
                _ir.EmitLoadConst( 0 );
                _ir.Emit( IROp.Ceq );
                break;
            case ExpressionType.LessThan:
                // For floats: clt (ordered) returns false when either operand is NaN — correct behavior
                // For unsigned: clt.un for proper unsigned comparison
                _ir.Emit( IsUnsigned( leftType ) ? IROp.CltUn : IROp.Clt, IsFloatingPoint( leftType ) ? 1 : 0 );
                break;
            case ExpressionType.GreaterThan:
                // For floats: cgt (ordered) returns false when either operand is NaN — correct behavior
                // For unsigned: cgt.un for proper unsigned comparison
                _ir.Emit( IsUnsigned( leftType ) ? IROp.CgtUn : IROp.Cgt, IsFloatingPoint( leftType ) ? 1 : 0 );
                break;
            case ExpressionType.LessThanOrEqual:
                // cgt.un: for float (NaN returns false) and unsigned types
                _ir.Emit( IsUnsignedOrFloat( leftType ) ? IROp.CgtUn : IROp.Cgt );
                _ir.EmitLoadConst( 0 );
                _ir.Emit( IROp.Ceq );
                break;
            case ExpressionType.GreaterThanOrEqual:
                // clt.un: for float (NaN returns false) and unsigned types
                _ir.Emit( IsUnsignedOrFloat( leftType ) ? IROp.CltUn : IROp.Clt );
                _ir.EmitLoadConst( 0 );
                _ir.Emit( IROp.Ceq );
                break;
            default:
                throw new NotSupportedException( $"Binary op {nodeType} is not supported." );
        }
    }

    /// <summary>
    /// Checks a 16-bit result again, because the stack calculates in 32 bits and overflows later.
    /// </summary>
    private void EmitSmallCheck( Type type )
    {
        if ( type == typeof( short ) )
            _ir.Emit( IROp.ConvertChecked, _ir.AddOperand( type ) );
        else if ( type == typeof( ushort ) )
            _ir.Emit( IROp.ConvertCheckedUn, _ir.AddOperand( type ) );
    }

    private void LowerLiftedBinary( BinaryExpression node, Type underlyingType )
    {
        var leftNullableType = node.Left.Type;
        var hasValueGetterA = leftNullableType.GetProperty( "HasValue" )!.GetGetMethod()!;
        var getValueOrDefaultA = leftNullableType.GetMethod( "GetValueOrDefault", Type.EmptyTypes )!;

        // Right operand may have a different nullable type (e.g., shifts: long? << int?)
        var rightNullableType = node.Right.Type;
        var hasValueGetterB = rightNullableType.GetProperty( "HasValue" )!.GetGetMethod()!;
        var getValueOrDefaultB = rightNullableType.GetMethod( "GetValueOrDefault", Type.EmptyTypes )!;

        // Store operands into temp locals using their correct types
        var tempA = _ir.DeclareLocal( leftNullableType, "$liftA" );
        var tempB = _ir.DeclareLocal( rightNullableType, "$liftB" );

        LowerExpression( node.Left );
        _ir.Emit( IROp.StoreLocal, tempA );
        LowerExpression( node.Right );
        _ir.Emit( IROp.StoreLocal, tempB );

        var isComparison = node.NodeType is ExpressionType.Equal or ExpressionType.NotEqual
            or ExpressionType.LessThan or ExpressionType.GreaterThan
            or ExpressionType.LessThanOrEqual or ExpressionType.GreaterThanOrEqual;

        var isEqualityOp = node.NodeType is ExpressionType.Equal or ExpressionType.NotEqual;

        if ( isComparison && !node.IsLiftedToNull )
        {
            // Lifted comparison returning bool (not bool?)
            LowerLiftedComparison( node, underlyingType, tempA, tempB,
                hasValueGetterA, getValueOrDefaultA,
                hasValueGetterB, getValueOrDefaultB,
                isEqualityOp );
        }
        else
        {
            // Lifted arithmetic returning Nullable<T>
            LowerLiftedArithmetic( node, underlyingType, leftNullableType, tempA, tempB,
                hasValueGetterA, getValueOrDefaultA,
                hasValueGetterB, getValueOrDefaultB );
        }
    }

    private void LowerLiftedComparison(
        BinaryExpression node, Type underlyingType,
        int tempA, int tempB,
        System.Reflection.MethodInfo hasValueGetterA,
        System.Reflection.MethodInfo getValueOrDefaultA,
        System.Reflection.MethodInfo hasValueGetterB,
        System.Reflection.MethodInfo getValueOrDefaultB,
        bool isEqualityOp )
    {
        var resultLocal = _ir.DeclareLocal( typeof( bool ), "$liftCmpResult" );
        var endLabel = _ir.DefineLabel();

        if ( isEqualityOp )
        {
            // Equality/inequality: null==null is true, null!=null is false
            var compareLabel = _ir.DefineLabel();
            var mismatchLabel = _ir.DefineLabel();
            var bothNullLabel = _ir.DefineLabel();
            var hasALocal = _ir.DeclareLocal( typeof( bool ), "$hasA" );
            var hasBLocal = _ir.DeclareLocal( typeof( bool ), "$hasB" );

            // hasA = tempA.HasValue
            _ir.Emit( IROp.LoadAddress, tempA );
            _ir.Emit( IROp.Call, _ir.AddOperand( hasValueGetterA ) );
            _ir.Emit( IROp.StoreLocal, hasALocal );

            // hasB = tempB.HasValue
            _ir.Emit( IROp.LoadAddress, tempB );
            _ir.Emit( IROp.Call, _ir.AddOperand( hasValueGetterB ) );
            _ir.Emit( IROp.StoreLocal, hasBLocal );

            // if (hasA != hasB) → one null, one not → mismatch
            _ir.Emit( IROp.LoadLocal, hasALocal );
            _ir.Emit( IROp.LoadLocal, hasBLocal );
            _ir.Emit( IROp.Ceq );
            _ir.Emit( IROp.BranchFalse, mismatchLabel );

            // hasA == hasB: if !hasA → both null
            _ir.Emit( IROp.LoadLocal, hasALocal );
            _ir.Emit( IROp.BranchFalse, bothNullLabel );

            // Both have values: compare
            _ir.MarkLabel( compareLabel );
            _ir.Emit( IROp.LoadAddress, tempA );
            _ir.Emit( IROp.Call, _ir.AddOperand( getValueOrDefaultA ) );
            EmitOperand( node.Method, 0, underlyingType );
            _ir.Emit( IROp.LoadAddress, tempB );
            _ir.Emit( IROp.Call, _ir.AddOperand( getValueOrDefaultB ) );
            EmitOperand( node.Method, 1, getValueOrDefaultB.ReturnType );
            EmitLiftedOp( node, underlyingType );
            _ir.Emit( IROp.StoreLocal, resultLocal );
            _ir.Emit( IROp.Branch, endLabel );

            // mismatchLabel: one null one not → Equal:false, NotEqual:true
            _ir.MarkLabel( mismatchLabel );
            _ir.EmitLoadConst( node.NodeType == ExpressionType.NotEqual ? 1 : 0 );
            _ir.Emit( IROp.StoreLocal, resultLocal );
            _ir.Emit( IROp.Branch, endLabel );

            // bothNullLabel: null==null → true, null!=null → false
            _ir.MarkLabel( bothNullLabel );
            _ir.EmitLoadConst( node.NodeType == ExpressionType.Equal ? 1 : 0 );
            _ir.Emit( IROp.StoreLocal, resultLocal );
        }
        else
        {
            // Relational: any null -> false
            var falseLabel = _ir.DefineLabel();

            ClearLocal( resultLocal, typeof( bool ) );

            _ir.Emit( IROp.LoadAddress, tempA );
            _ir.Emit( IROp.Call, _ir.AddOperand( hasValueGetterA ) );
            _ir.Emit( IROp.BranchFalse, falseLabel );

            _ir.Emit( IROp.LoadAddress, tempB );
            _ir.Emit( IROp.Call, _ir.AddOperand( hasValueGetterB ) );
            _ir.Emit( IROp.BranchFalse, falseLabel );

            // Both have values: compare
            _ir.Emit( IROp.LoadAddress, tempA );
            _ir.Emit( IROp.Call, _ir.AddOperand( getValueOrDefaultA ) );
            EmitOperand( node.Method, 0, underlyingType );
            _ir.Emit( IROp.LoadAddress, tempB );
            _ir.Emit( IROp.Call, _ir.AddOperand( getValueOrDefaultB ) );
            EmitOperand( node.Method, 1, getValueOrDefaultB.ReturnType );
            EmitLiftedOp( node, underlyingType );
            _ir.Emit( IROp.StoreLocal, resultLocal );

            // falseLabel: resultLocal is already 0 (false)
            _ir.MarkLabel( falseLabel );
        }

        // endLabel: push result
        _ir.MarkLabel( endLabel );
        _ir.Emit( IROp.LoadLocal, resultLocal );
    }

    /// <summary>
    /// Applies the operator to the two values inside the nullables, by its method when it has one.
    /// </summary>
    private void EmitLiftedOp( BinaryExpression node, Type underlyingType )
    {
        if ( node.Method != null )
            _ir.Emit( IROp.Call, _ir.AddOperand( node.Method ) );
        else
            EmitBinaryOp( node.NodeType, underlyingType );
    }

    private void LowerLiftedArithmetic(
        BinaryExpression node, Type underlyingType, Type nullableType,
        int tempA, int tempB,
        System.Reflection.MethodInfo hasValueGetterA,
        System.Reflection.MethodInfo getValueOrDefaultA,
        System.Reflection.MethodInfo hasValueGetterB,
        System.Reflection.MethodInfo getValueOrDefaultB )
    {
        // bool? & bool? and bool? | bool? use three-valued SQL-like logic:
        //   false & null = false,  null & false = false  (false dominates And)
        //   true  | null = true,   null | true  = true   (true  dominates Or)
        if ( underlyingType == typeof( bool ) && node.Method == null &&
             node.NodeType is ExpressionType.And or ExpressionType.Or )
        {
            LowerLiftedBoolLogic( node.NodeType, nullableType, tempA, tempB,
                hasValueGetterA, getValueOrDefaultA, hasValueGetterB, getValueOrDefaultB );
            return;
        }

        var endLabel = _ir.DefineLabel();
        var resultLocal = _ir.DeclareLocal( node.Type, "$liftResult" );

        ClearLocal( resultLocal, node.Type );

        // if (!tempA.HasValue) goto endLabel (result stays null)
        _ir.Emit( IROp.LoadAddress, tempA );
        _ir.Emit( IROp.Call, _ir.AddOperand( hasValueGetterA ) );
        _ir.Emit( IROp.BranchFalse, endLabel );

        // if (!tempB.HasValue) goto endLabel (result stays null)
        _ir.Emit( IROp.LoadAddress, tempB );
        _ir.Emit( IROp.Call, _ir.AddOperand( hasValueGetterB ) );
        _ir.Emit( IROp.BranchFalse, endLabel );

        // Both have values: extract, apply op, wrap
        _ir.Emit( IROp.LoadAddress, tempA );
        _ir.Emit( IROp.Call, _ir.AddOperand( getValueOrDefaultA ) );
        EmitOperand( node.Method, 0, underlyingType );
        _ir.Emit( IROp.LoadAddress, tempB );
        _ir.Emit( IROp.Call, _ir.AddOperand( getValueOrDefaultB ) );
        EmitOperand( node.Method, 1, getValueOrDefaultB.ReturnType );

        // When a method override exists (e.g., decimal operators, Math.Pow), call it directly.
        // Otherwise use the standard IL opcode.
        EmitLiftedOp( node, underlyingType );

        // Wrap result: new Nullable<T>(result). A comparison gives a bool?, whatever it compares.
        var ctor = node.Type.GetConstructor( [Nullable.GetUnderlyingType( node.Type )!] )!;
        _ir.Emit( IROp.NewObj, _ir.AddOperand( ctor ) );
        _ir.Emit( IROp.StoreLocal, resultLocal );

        // endLabel: push result (either computed or default null)
        _ir.MarkLabel( endLabel );
        _ir.Emit( IROp.LoadLocal, resultLocal );
    }

    private void LowerLiftedBoolLogic(
        ExpressionType nodeType,
        Type nullableType,
        int tempA, int tempB,
        System.Reflection.MethodInfo hasValueGetterA,
        System.Reflection.MethodInfo getValueOrDefaultA,
        System.Reflection.MethodInfo hasValueGetterB,
        System.Reflection.MethodInfo getValueOrDefaultB )
    {
        // Three-valued logic for bool? & bool? and bool? | bool?:
        //   And: if either is known-false  → result = false (dominates)
        //        else if both non-null     → result = a & b (must both be true)
        //        else                      → result = null
        //   Or:  if either is known-true   → result = true  (dominates)
        //        else if both non-null     → result = a | b (must both be false)
        //        else                      → result = null

        var resultLocal = _ir.DeclareLocal( nullableType, "$liftBoolResult" );
        ClearLocal( resultLocal, nullableType );

        var endLabel = _ir.DefineLabel();
        var checkBLabel = _ir.DefineLabel();
        var checkBothLabel = _ir.DefineLabel();
        var ctor = nullableType.GetConstructor( [typeof( bool )] )!;

        bool isAnd = nodeType == ExpressionType.And;

        // --- Phase 1: check if A is the dominating value ---
        // For And: dominating = false (HasValue && !GetValueOrDefault)
        // For Or:  dominating = true  (HasValue &&  GetValueOrDefault)

        // if (!tempA.HasValue) goto checkBLabel  (A is null, can't dominate)
        _ir.Emit( IROp.LoadAddress, tempA );
        _ir.Emit( IROp.Call, _ir.AddOperand( hasValueGetterA ) );
        _ir.Emit( IROp.BranchFalse, checkBLabel );

        // Load A's value
        _ir.Emit( IROp.LoadAddress, tempA );
        _ir.Emit( IROp.Call, _ir.AddOperand( getValueOrDefaultA ) );

        // For And: branch to checkBLabel if A is true (not dominating)
        // For Or:  branch to checkBLabel if A is false (not dominating)
        if ( isAnd )
            _ir.Emit( IROp.BranchTrue, checkBLabel );
        else
            _ir.Emit( IROp.BranchFalse, checkBLabel );

        // A is the dominating value → result = new bool?(dominatingBool)
        _ir.EmitLoadConst( isAnd ? 0 : 1 );
        _ir.Emit( IROp.NewObj, _ir.AddOperand( ctor ) );
        _ir.Emit( IROp.StoreLocal, resultLocal );
        _ir.Emit( IROp.Branch, endLabel );

        // --- Phase 2: check if B is the dominating value ---
        _ir.MarkLabel( checkBLabel );

        // if (!tempB.HasValue) goto checkBothLabel (B is null, can't dominate)
        _ir.Emit( IROp.LoadAddress, tempB );
        _ir.Emit( IROp.Call, _ir.AddOperand( hasValueGetterB ) );
        _ir.Emit( IROp.BranchFalse, checkBothLabel );

        // Load B's value
        _ir.Emit( IROp.LoadAddress, tempB );
        _ir.Emit( IROp.Call, _ir.AddOperand( getValueOrDefaultB ) );

        // For And: branch to checkBothLabel if B is true (not dominating)
        // For Or:  branch to checkBothLabel if B is false (not dominating)
        if ( isAnd )
            _ir.Emit( IROp.BranchTrue, checkBothLabel );
        else
            _ir.Emit( IROp.BranchFalse, checkBothLabel );

        // B is the dominating value → result = new bool?(dominatingBool)
        _ir.EmitLoadConst( isAnd ? 0 : 1 );
        _ir.Emit( IROp.NewObj, _ir.AddOperand( ctor ) );
        _ir.Emit( IROp.StoreLocal, resultLocal );
        _ir.Emit( IROp.Branch, endLabel );

        // --- Phase 3: neither is dominating ---
        // A is either null or non-dominating; B is either null or non-dominating.
        // If both have values → both are non-dominating → apply the op (result = a & b or a | b)
        // If either is null   → result = null (stays default)
        _ir.MarkLabel( checkBothLabel );

        // if (!tempA.HasValue) goto endLabel (result stays null)
        _ir.Emit( IROp.LoadAddress, tempA );
        _ir.Emit( IROp.Call, _ir.AddOperand( hasValueGetterA ) );
        _ir.Emit( IROp.BranchFalse, endLabel );

        // if (!tempB.HasValue) goto endLabel (result stays null)
        _ir.Emit( IROp.LoadAddress, tempB );
        _ir.Emit( IROp.Call, _ir.AddOperand( hasValueGetterB ) );
        _ir.Emit( IROp.BranchFalse, endLabel );

        // Both non-null and non-dominating → compute a op b
        _ir.Emit( IROp.LoadAddress, tempA );
        _ir.Emit( IROp.Call, _ir.AddOperand( getValueOrDefaultA ) );
        _ir.Emit( IROp.LoadAddress, tempB );
        _ir.Emit( IROp.Call, _ir.AddOperand( getValueOrDefaultB ) );
        _ir.Emit( isAnd ? IROp.And : IROp.Or );
        _ir.Emit( IROp.NewObj, _ir.AddOperand( ctor ) );
        _ir.Emit( IROp.StoreLocal, resultLocal );

        _ir.MarkLabel( endLabel );
        _ir.Emit( IROp.LoadLocal, resultLocal );
    }

    /// <summary>
    /// Writes out a short-circuit operator on a bool? or on a type with operators of its own. The
    /// right side only runs when the left side doesn't settle the result.
    /// </summary>
    private static Expression ExpandLogic( BinaryExpression node )
    {
        var isAnd = node.NodeType == ExpressionType.AndAlso;
        var left = Expression.Variable( node.Left.Type, "$left" );
        var assign = Expression.Assign( left, node.Left );

        if ( node.Method == null )
        {
            // null doesn't settle it: null && false is false

            return Expression.Block(
                [left],
                assign,
                Expression.Condition(
                    Expression.Equal( left, Expression.Constant( !isAnd, left.Type ) ),
                    left,
                    isAnd ? Expression.And( left, node.Right ) : Expression.Or( left, node.Right ) ) );
        }

        var valueType = node.Method.GetParameters()[0].ParameterType;
        var settles = valueType.GetMethod( isAnd ? "op_False" : "op_True", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy, null, [valueType], null )!;

        if ( valueType == left.Type )
        {
            return Expression.Block(
                [left],
                assign,
                Expression.Condition( Expression.Call( settles, left ), left, Expression.Call( node.Method, left, node.Right ), node.Type ) );
        }

        // Lifted: null on either side gives null

        var right = Expression.Variable( node.Right.Type, "$right" );
        var none = Expression.Default( node.Type );

        return Expression.Block(
            [left, right],
            assign,
            Expression.Condition(
                Expression.Property( left, "HasValue" ),
                Expression.Condition(
                    Expression.Call( settles, Value( left ) ),
                    left,
                    Expression.Block(
                        Expression.Assign( right, node.Right ),
                        Expression.Condition(
                            Expression.Property( right, "HasValue" ),
                            Expression.Convert( Expression.Call( node.Method, Value( left ), Value( right ) ), node.Type ),
                            none ) ) ),
                none ) );

        static Expression Value( Expression nullable ) => Expression.Call( nullable, "GetValueOrDefault", null );
    }

    private void LowerAndAlso( BinaryExpression node )
    {
        if ( node.Method != null || node.Type != typeof( bool ) )
        {
            LowerExpression( ExpandLogic( node ) );
            return;
        }

        // Short-circuit: if left is false, leave it on the stack and skip right.
        // Dup the left value so BranchFalse can consume one copy while the other remains.
        var endLabel = _ir.DefineLabel();

        LowerExpression( node.Left );
        _ir.Emit( IROp.Dup );                    // [left, left]
        _ir.Emit( IROp.BranchFalse, endLabel );  // false → [left] on stack, jump to end
        _ir.Emit( IROp.Pop );                    // left was true → discard it
        LowerExpression( node.Right );           // result is right

        _ir.MarkLabel( endLabel );
        // Result (left=false or right) is on the stack.
    }

    private void LowerOrElse( BinaryExpression node )
    {
        if ( node.Method != null || node.Type != typeof( bool ) )
        {
            LowerExpression( ExpandLogic( node ) );
            return;
        }

        // Short-circuit: if left is true, leave it on the stack and skip right.
        // Dup the left value so BranchTrue can consume one copy while the other remains.
        var endLabel = _ir.DefineLabel();

        LowerExpression( node.Left );
        _ir.Emit( IROp.Dup );                   // [left, left]
        _ir.Emit( IROp.BranchTrue, endLabel );  // true → [left] on stack, jump to end
        _ir.Emit( IROp.Pop );                   // left was false → discard it
        LowerExpression( node.Right );          // result is right

        _ir.MarkLabel( endLabel );
        // Result (left=true or right) is on the stack.
    }

    private void LowerUnary( UnaryExpression node )
    {
        // Check for lifted nullable operations BEFORE checking node.Method.
        // When the operand is nullable (e.g., Negate(decimal?)), node.Method may point
        // to the non-nullable underlying method (e.g., decimal.op_UnaryNegation(decimal)).
        // We must go through the lifted null-propagation path instead of calling the method directly.
        // A method that takes the nullable itself is not lifted, and is called as it is.
        var operandUnderlying = Nullable.GetUnderlyingType( node.Operand.Type );

        if ( operandUnderlying != null && Nullable.GetUnderlyingType( node.Type ) != null && ( node.IsLifted || node.Method == null ) )
        {
            LowerLiftedUnary( node, operandUnderlying );
            return;
        }

        // Non-nullable operator overload
        if ( node.Method != null )
        {
            LowerOperator( node.Method, node.Operand );
            return;
        }

        LowerExpression( node.Operand );
        EmitUnaryOp( node.NodeType, node.Type );
    }

    private void EmitUnaryOp( ExpressionType nodeType, Type type )
    {
        switch ( nodeType )
        {
            case ExpressionType.Negate:
                _ir.Emit( IROp.Negate );
                EmitCut( type );
                break;
            case ExpressionType.NegateChecked when IsFloatingPoint( type ):
                _ir.Emit( IROp.Negate ); // it has no overflow, and 0 - 0 would lose the sign of -0
                break;
            case ExpressionType.NegateChecked:
            {
                // Checked negate: 0 - value with overflow detection.
                // The operand is already on the stack. Store to temp, push 0, reload, sub.ovf.
                var temp = _ir.DeclareLocal( type, "$neg_temp" );
                _ir.Emit( IROp.StoreLocal, temp );
                _ir.EmitLoadConst( GetZeroForType( type ) );
                _ir.Emit( IROp.LoadLocal, temp );
                _ir.Emit( IROp.SubChecked );
                EmitSmallCheck( type );
                break;
            }
            case ExpressionType.Not:
                if ( type == typeof( bool ) )
                {
                    // Boolean Not: ldc.i4.0 + ceq (true→false, false→true)
                    // Bitwise 'not' on bool(1) gives 0xFFFFFFFE which is still truthy.
                    _ir.EmitLoadConst( 0 );
                    _ir.Emit( IROp.Ceq );
                }
                else
                {
                    _ir.Emit( IROp.Not );
                    EmitCut( type );
                }
                break;
            case ExpressionType.OnesComplement:
                _ir.Emit( IROp.Not );
                EmitCut( type );
                break;
            case ExpressionType.UnaryPlus:
                // No-op: value is already on the stack
                break;
            case ExpressionType.Increment:
                _ir.EmitLoadConst( GetOneForType( type ) );
                _ir.Emit( IROp.Add );
                EmitCut( type );
                break;
            case ExpressionType.Decrement:
                _ir.EmitLoadConst( GetOneForType( type ) );
                _ir.Emit( IROp.Sub );
                EmitCut( type );
                break;
            case ExpressionType.IsTrue:
                // bool value is already on the stack as 0 or 1; no-op
                break;
            case ExpressionType.IsFalse:
                // Negate: false (0) → true (1), true (1) → false (0)
                _ir.EmitLoadConst( 0 );
                _ir.Emit( IROp.Ceq );
                break;
            default:
                throw new NotSupportedException( $"Unary op {nodeType} is not supported." );
        }
    }

    private void LowerLiftedUnary( UnaryExpression node, Type underlyingType )
    {
        var nullableType = node.Operand.Type;
        var hasValueGetter = nullableType.GetProperty( "HasValue" )!.GetGetMethod()!;
        var getValueOrDefault = nullableType.GetMethod( "GetValueOrDefault", Type.EmptyTypes )!;

        var endLabel = _ir.DefineLabel();
        var resultLocal = _ir.DeclareLocal( node.Type, "$liftResult" ); // an operator can give another type
        var tempOperand = _ir.DeclareLocal( nullableType, "$liftOp" );

        ClearLocal( resultLocal, node.Type );

        // Store operand
        LowerExpression( node.Operand );
        _ir.Emit( IROp.StoreLocal, tempOperand );

        // if (!operand.HasValue) goto endLabel (result stays null)
        _ir.Emit( IROp.LoadAddress, tempOperand );
        _ir.Emit( IROp.Call, _ir.AddOperand( hasValueGetter ) );
        _ir.Emit( IROp.BranchFalse, endLabel );

        // Has value: extract, apply op, wrap
        _ir.Emit( IROp.LoadAddress, tempOperand );
        _ir.Emit( IROp.Call, _ir.AddOperand( getValueOrDefault ) );

        // When a method override exists (e.g., decimal.op_UnaryNegation), call it directly
        // on the extracted underlying value. Otherwise use the standard IL opcode.
        if ( node.Method != null )
        {
            EmitOperand( node.Method, 0, underlyingType );
            _ir.Emit( IROp.Call, _ir.AddOperand( node.Method ) );
        }
        else
        {
            EmitUnaryOp( node.NodeType, underlyingType );
        }

        // Wrap result: new Nullable<T>(result)
        var ctor = node.Type.GetConstructor( [Nullable.GetUnderlyingType( node.Type )!] )!;
        _ir.Emit( IROp.NewObj, _ir.AddOperand( ctor ) );
        _ir.Emit( IROp.StoreLocal, resultLocal );

        // endLabel: push result (either computed or default null)
        _ir.MarkLabel( endLabel );
        _ir.Emit( IROp.LoadLocal, resultLocal );
    }

    private void LowerConvert( UnaryExpression node )
    {
        var sourceType = node.Operand.Type;
        var targetType = node.Type;

        var sourceUnderlying = Nullable.GetUnderlyingType( sourceType );
        var targetUnderlying = Nullable.GetUnderlyingType( targetType );

        // A lifted conversion changes the value inside, unless its method takes the nullable itself
        var parameterType = node.Method?.GetParameters()[0].ParameterType;
        var takesNullable = ( parameterType is { IsByRef: true } ? parameterType.GetElementType() : parameterType ) == sourceType;

        // Nullable<S> -> Nullable<T>: null-propagating conversion
        if ( sourceUnderlying != null && targetUnderlying != null && !takesNullable && ( sourceType != targetType || node.Method != null ) )
        {
            LowerNullableToNullableConvert( node, sourceType, targetType, sourceUnderlying, targetUnderlying );
            return;
        }

        var isUnwrapped = sourceUnderlying != null && !takesNullable;
        var writeBacks = default( List<Action> );

        // A method whose result is made nullable is given a copy, also when it takes a reference
        var isCopied = targetUnderlying != null && node.Method?.ReturnType == targetUnderlying;

        if ( node.Method != null && !isUnwrapped && !isCopied )
        {
            writeBacks = LowerArguments( node.Method.GetParameters(), [node.Operand] );
        }
        else
        {
            LowerExpression( node.Operand );

            if ( !isUnwrapped )
                EmitOperand( node.Method, 0, sourceType );
        }

        // Identity conversion -- no-op
        if ( sourceType == targetType && node.Method == null )
            return;

        // The conversions of a value: S -> T, Nullable<S> -> T and S -> Nullable<T>
        if ( node.Method != null || ( sourceType.IsValueType && targetType.IsValueType ) )
        {
            // Nullable<S>.Value throws when there is none
            if ( isUnwrapped )
            {
                var temp = _ir.DeclareLocal( sourceType, "$nullable_temp" );
                _ir.Emit( IROp.StoreLocal, temp );
                _ir.Emit( IROp.LoadAddress, temp );
                _ir.Emit( IROp.Call, _ir.AddOperand( sourceType.GetProperty( "Value" )!.GetGetMethod()! ) );
                EmitOperand( node.Method, 0, sourceUnderlying! );
            }

            EmitValueConvert( node, isUnwrapped ? sourceUnderlying! : sourceType, targetUnderlying ?? targetType );

            var isWrapped = targetUnderlying != null && ( node.Method == null || node.Method.ReturnType == targetUnderlying );

            if ( isWrapped )
                _ir.Emit( IROp.NewObj, _ir.AddOperand( targetType.GetConstructor( [targetUnderlying!] )! ) );

            WriteBack( writeBacks );
            return;
        }

        // Reference type conversions
        if ( !targetType.IsValueType && !sourceType.IsValueType )
        {
            // Reference to reference: castclass
            _ir.Emit( IROp.CastClass, _ir.AddOperand( targetType ) );
            return;
        }

        // Unboxing: reference type -> value type
        if ( !sourceType.IsValueType && targetType.IsValueType )
        {
            _ir.Emit( IROp.UnboxAny, _ir.AddOperand( targetType ) );
            return;
        }

        // Boxing: value type -> reference type
        if ( sourceType.IsValueType && !targetType.IsValueType )
        {
            _ir.Emit( IROp.Box, _ir.AddOperand( sourceType ) );

            // Any struct converts to any interface, and the box may not have it
            if ( !targetType.IsAssignableFrom( sourceUnderlying ?? sourceType ) )
                _ir.Emit( IROp.CastClass, _ir.AddOperand( targetType ) );

            return;
        }
    }

    /// <summary>
    /// Converts the value on the stack. Neither type is nullable.
    /// </summary>
    private void EmitValueConvert( UnaryExpression node, Type sourceType, Type targetType )
    {
        if ( node.Method != null )
        {
            _ir.Emit( IROp.Call, _ir.AddOperand( node.Method ) );
            return;
        }

        // An enum converts as the number it holds
        var source = sourceType.IsEnum ? Enum.GetUnderlyingType( sourceType ) : sourceType;
        var target = targetType.IsEnum ? Enum.GetUnderlyingType( targetType ) : targetType;

        if ( source == target )
            return;

        var isChecked = node.NodeType == ExpressionType.ConvertChecked;

        // The stack holds no sign, so an unsigned source has to say that it has none. A real
        // number goes to a ulong the same way.

        var isUnsigned = IsUnsigned( source ) || source == typeof( char ) || source == typeof( nuint ) ||
            ( !isChecked && IsFloatingPoint( source ) && target == typeof( ulong ) );

        var op = (isChecked, isUnsigned) switch
        {
            (true, true) => IROp.ConvertCheckedUn,
            (true, false) => IROp.ConvertChecked,
            (false, true) => IROp.ConvertUn,
            (false, false) => IROp.Convert
        };

        _ir.Emit( op, _ir.AddOperand( target ) );
    }

    private void LowerNullableToNullableConvert(
        UnaryExpression node,
        Type sourceNullable, Type targetNullable,
        Type sourceUnderlying, Type targetUnderlying )
    {
        var endLabel = _ir.DefineLabel();
        var srcLocal = _ir.DeclareLocal( sourceNullable, "$convSrc" );
        var resultLocal = _ir.DeclareLocal( targetNullable, "$convResult" );
        ClearLocal( resultLocal, targetNullable );

        LowerExpression( node.Operand );
        _ir.Emit( IROp.StoreLocal, srcLocal );

        var hasValueGetter = sourceNullable.GetProperty( "HasValue" )!.GetGetMethod()!;
        var getValueOrDefault = sourceNullable.GetMethod( "GetValueOrDefault", Type.EmptyTypes )!;

        // if (!src.HasValue) goto endLabel (result stays null)
        _ir.Emit( IROp.LoadAddress, srcLocal );
        _ir.Emit( IROp.Call, _ir.AddOperand( hasValueGetter ) );
        _ir.Emit( IROp.BranchFalse, endLabel );

        // Has value: extract, convert, wrap
        _ir.Emit( IROp.LoadAddress, srcLocal );
        _ir.Emit( IROp.Call, _ir.AddOperand( getValueOrDefault ) );

        EmitOperand( node.Method, 0, sourceUnderlying );
        EmitValueConvert( node, sourceUnderlying, targetUnderlying );

        // Wrap in Nullable<T>, unless the method gives one, which can be null
        if ( node.Method?.ReturnType != targetNullable )
        {
            var ctor = targetNullable.GetConstructor( [targetUnderlying] )!;
            _ir.Emit( IROp.NewObj, _ir.AddOperand( ctor ) );
        }

        _ir.Emit( IROp.StoreLocal, resultLocal );

        _ir.MarkLabel( endLabel );
        _ir.Emit( IROp.LoadLocal, resultLocal );
    }

    private void LowerTypeAs( UnaryExpression node )
    {
        LowerExpression( node.Operand );

        if ( node.Operand.Type.IsValueType )
            _ir.Emit( IROp.Box, _ir.AddOperand( node.Operand.Type ) );

        _ir.Emit( IROp.IsInst, _ir.AddOperand( node.Type ) );

        // The only value type here is a nullable. It is still boxed, or null.
        if ( node.Type.IsValueType )
            _ir.Emit( IROp.UnboxAny, _ir.AddOperand( node.Type ) );
    }

    private void LowerTypeIs( TypeBinaryExpression node )
    {
        // Nothing is only void, and only nothing is
        if ( node.Expression.Type == typeof( void ) || node.TypeOperand == typeof( void ) )
        {
            LowerKnown( node.Expression, node.Expression.Type == node.TypeOperand );
            return;
        }

        // Push instance, isinst, ldnull, cgt.un (produces bool)
        LowerExpression( node.Expression );

        // Box value types before isinst
        if ( node.Expression.Type.IsValueType )
        {
            _ir.Emit( IROp.Box, _ir.AddOperand( node.Expression.Type ) );
        }

        _ir.Emit( IROp.IsInst, _ir.AddOperand( node.TypeOperand ) );
        _ir.Emit( IROp.LoadNull );
        _ir.Emit( IROp.CgtUn );
    }

    private void LowerMethodCall( MethodCallExpression node )
    {
        var instanceType = node.Object?.Type;

        if ( instanceType is { IsValueType: true } && !node.Method.IsVirtual && !node.Method.DeclaringType!.IsValueType )
        {
            // A method that object or Enum defines, such as GetType, takes a boxed value

            LowerExpression( node.Object );
            _ir.Emit( IROp.Box, _ir.AddOperand( instanceType ) );
            instanceType = node.Method.DeclaringType;
        }
        else if ( node.Object != null )
        {
            LowerInstance( node.Object );
        }

        var writeBacks = LowerArguments( node.Method.GetParameters(), node.Arguments );

        EmitCall( instanceType, node.Method );
        WriteBack( writeBacks );
    }

    /// <summary>
    /// Lowers the instance that a member belongs to. A value type is given by address, so a
    /// member that changes it changes the original.
    /// </summary>
    private void LowerInstance( Expression instance )
    {
        if ( instance.Type.IsValueType )
            EmitLoadAddress( instance );
        else
            LowerExpression( instance );
    }

    /// <summary>
    /// Calls a method on what <see cref="LowerInstance"/> put on the stack, beneath the arguments.
    /// </summary>
    private void EmitCall( Type? instanceType, MethodInfo method )
    {
        // callvirt also checks for a null instance, which a plain call does not

        if ( method.IsStatic || ( instanceType!.IsValueType && !method.IsVirtual ) )
        {
            _ir.Emit( IROp.Call, _ir.AddOperand( method ) );
            return;
        }

        if ( instanceType.IsValueType )
            _ir.Emit( IROp.Constrained, _ir.AddOperand( instanceType ) );

        _ir.Emit( IROp.CallVirt, _ir.AddOperand( method ) );
    }

    /// <summary>
    /// Lowers arguments, giving a by-ref parameter an address. A property has none, so it is
    /// passed as a local and set from it once the call returns, by <see cref="WriteBack"/>.
    /// </summary>
    private List<Action>? LowerArguments( ParameterInfo[] parameters, IReadOnlyList<Expression> arguments )
    {
        List<Action>? writeBacks = null;

        for ( var i = 0; i < arguments.Count; i++ )
        {
            if ( i >= parameters.Length || !parameters[i].ParameterType.IsByRef )
                LowerExpression( arguments[i] );
            else if ( EmitPropertyAddress( arguments[i] ) is { } writeBack )
                ( writeBacks ??= [] ).Add( writeBack );
        }

        return writeBacks;
    }

    private static void WriteBack( List<Action>? writeBacks )
    {
        if ( writeBacks == null )
            return;

        foreach ( var writeBack in writeBacks )
            writeBack();
    }

    /// <summary>
    /// Loads an address to pass by reference. For a property that can be set, that is the
    /// address of a local, and the result stores the local back.
    /// </summary>
    private Action? EmitPropertyAddress( Expression node )
    {
        var (instance, property, arguments) = node switch
        {
            MemberExpression { Member: PropertyInfo member } access => (access.Expression, member, (IReadOnlyList<Expression>) []),
            IndexExpression { Indexer: { } indexer } access => (access.Object, indexer, access.Arguments),
            _ => (null, null, [])
        };

        if ( property?.GetSetMethod( true ) is not { } setter || property.GetGetMethod( true ) is not { } getter )
        {
            EmitLoadAddress( node );
            return null;
        }

        // The instance and the index are worked out once, for both the read and the write

        var held = new List<int>( arguments.Count + 1 );

        if ( instance != null )
        {
            LowerInstance( instance );
            Hold( instance.Type.IsValueType ? instance.Type.MakeByRefType() : instance.Type );
        }

        foreach ( var argument in arguments )
        {
            LowerExpression( argument );
            Hold( argument.Type );
        }

        var value = _ir.DeclareLocal( node.Type, "$ref_value" );

        LoadHeld();
        EmitCall( instance?.Type, getter );
        _ir.Emit( IROp.StoreLocal, value );
        _ir.Emit( IROp.LoadAddress, value );

        return () =>
        {
            LoadHeld();
            _ir.Emit( IROp.LoadLocal, value );
            EmitCall( instance?.Type, setter );
        };

        void Hold( Type type )
        {
            var local = _ir.DeclareLocal( type, "$ref_part" );
            _ir.Emit( IROp.StoreLocal, local );
            held.Add( local );
        }

        void LoadHeld()
        {
            foreach ( var local in held )
                _ir.Emit( IROp.LoadLocal, local );
        }
    }

    private void LowerConditional( ConditionalExpression node )
    {
        var isVoidConditional = node.Type == typeof( void );

        if ( isVoidConditional && node.IfFalse is DefaultExpression { Type: var t } && t == typeof( void ) )
        {
            // IfThen pattern: void conditional with no else
            var endLabel = _ir.DefineLabel();

            LowerExpression( node.Test );
            _ir.Emit( IROp.BranchFalse, endLabel );

            LowerExpression( node.IfTrue );
            if ( node.IfTrue.Type != typeof( void ) )
            {
                _ir.Emit( IROp.Pop );
            }

            _ir.MarkLabel( endLabel );
        }
        else
        {
            // Full ternary or IfThenElse
            var falseLabel = _ir.DefineLabel();
            var endLabel = _ir.DefineLabel();

            LowerExpression( node.Test );
            _ir.Emit( IROp.BranchFalse, falseLabel );

            LowerExpression( node.IfTrue );
            if ( isVoidConditional && node.IfTrue.Type != typeof( void ) )
            {
                _ir.Emit( IROp.Pop );
            }

            if ( !isVoidConditional )
            {
                // Both branches leave their result on the stack at endLabel.
                // CIL allows a consistent non-zero stack depth at merge points.
                _ir.Emit( IROp.Branch, endLabel );

                _ir.MarkLabel( falseLabel );
                LowerExpression( node.IfFalse );

                _ir.MarkLabel( endLabel );
                // Result is on the stack from whichever branch was taken.
            }
            else
            {
                _ir.Emit( IROp.Branch, endLabel );

                _ir.MarkLabel( falseLabel );
                LowerExpression( node.IfFalse );
                if ( node.IfFalse.Type != typeof( void ) )
                {
                    _ir.Emit( IROp.Pop );
                }

                _ir.MarkLabel( endLabel );
            }
        }
    }

    /// <summary>
    /// Emit the address of an expression onto the evaluation stack, suitable for passing
    /// as a <c>ref</c>/<c>out</c>/<c>in</c> argument or as the instance of a value type. An
    /// expression that is not a place, such as the result of a call, is copied to a local.
    /// </summary>
    private void EmitLoadAddress( Expression node )
    {
        switch ( node )
        {
            case ParameterExpression param when IsCaptured( param ) && _strongBoxLocalMap?.TryGetValue( param, out var boxLocal ) == true
                                                && param.Type is not TypeBuilder:
                _ir.Emit( IROp.LoadLocal, boxLocal );
                _ir.Emit( IROp.LoadFieldAddress, _ir.AddOperand( StrongBoxType( param.Type ).GetField( "Value" )! ) );
                return;

            case ParameterExpression param when _localMap != null && _localMap.TryGetValue( param, out var localIndex ):
                _ir.Emit( IROp.LoadAddress, localIndex );
                return;

            case ParameterExpression param when _parameterMap.TryGetValue( param, out var argIndex ):
                // Byref parameters already hold a managed pointer — ldarg loads it directly.
                // Non-byref: ldarga loads the address of the value in the argument slot.
                _ir.Emit( param.IsByRef ? IROp.LoadArg : IROp.LoadArgAddress, argIndex );
                return;

            // A read-only or const field is copied, so nothing can change it
            case MemberExpression { Member: FieldInfo { IsInitOnly: false, IsLiteral: false } field } member:
                if ( field.IsStatic )
                {
                    _ir.Emit( IROp.LoadStaticFieldAddress, _ir.AddOperand( field ) );
                    return;
                }

                LowerInstance( member.Expression! );
                _ir.Emit( IROp.LoadFieldAddress, _ir.AddOperand( field ) );
                return;

            case BinaryExpression { NodeType: ExpressionType.ArrayIndex } element:
                EmitElementAddress( element.Left, [element.Right], element.Type );
                return;

            case IndexExpression { Indexer: null } element:
                EmitElementAddress( element.Object!, element.Arguments, element.Type );
                return;

            // ArrayIndex over more than one dimension is a call to the array's own Get method
            case MethodCallExpression { Object: { Type.IsArray: true } array, Method.Name: "Get" } element:
                EmitElementAddress( array, element.Arguments, element.Type );
                return;

            case UnaryExpression { NodeType: ExpressionType.Unbox } unbox when unbox.Type.IsValueType && Nullable.GetUnderlyingType( unbox.Type ) == null:
                LowerExpression( unbox.Operand );
                _ir.Emit( IROp.Unbox, _ir.AddOperand( unbox.Type ) );
                return;

            default:
                // Complex expression: lower it, store to a temp local, load address of temp.
                LowerExpression( node );
                var temp = _ir.DeclareLocal( node.Type, "$addr_temp" );
                _ir.Emit( IROp.StoreLocal, temp );
                _ir.Emit( IROp.LoadAddress, temp );
                return;
        }
    }

    private void EmitElementAddress( Expression array, IReadOnlyList<Expression> indexes, Type elementType )
    {
        LowerExpression( array );

        foreach ( var index in indexes )
            LowerExpression( index );

        if ( array.Type.IsSZArray )
            _ir.Emit( IROp.LoadElementAddress, _ir.AddOperand( elementType ) );
        else
            _ir.Emit( IROp.Call, _ir.AddOperand( array.Type.GetMethod( "Address" )! ) );
    }

    private void LowerMemberAccess( MemberExpression node )
    {
        if ( node.Member is FieldInfo field )
        {
            if ( field.IsLiteral )
            {
                // A const has no storage to load from, so its value is written in place. The
                // raw value of an enum member is a number, which is what IL holds for it.

                if ( field.GetRawConstantValue() is { } value )
                    _ir.EmitLoadConst( value, field.FieldType );
                else
                    _ir.Emit( IROp.LoadNull );
            }
            else if ( field.IsStatic )
            {
                _ir.Emit( IROp.LoadStaticField, _ir.AddOperand( field ) );
            }
            else
            {
                LowerExpression( node.Expression! );
                _ir.Emit( IROp.LoadField, _ir.AddOperand( field ) );
            }
        }
        else if ( node.Member is PropertyInfo property )
        {
            var getter = property.GetGetMethod( true )
                ?? throw new InvalidOperationException( $"Property '{property.Name}' has no getter." );

            if ( !getter.IsStatic )
                LowerInstance( node.Expression! );

            EmitCall( node.Expression?.Type, getter );
        }
        else
        {
            throw new NotSupportedException( $"Member type {node.Member.GetType().Name} is not supported." );
        }
    }

    private void LowerNewObject( NewExpression node )
    {
        if ( node.Constructor == null )
        {
            // Value type default construction (no constructor).
            // CLR zeros locals on declaration.
            var temp = _ir.DeclareLocal( node.Type, "$newDefault" );
            _ir.Emit( IROp.LoadLocal, temp );
            return;
        }

        if ( node.Constructor.DeclaringType!.IsAbstract )
            throw new InvalidOperationException( $"Can't make an instance of the abstract type '{node.Constructor.DeclaringType}'." );

        var writeBacks = LowerArguments( node.Constructor.GetParameters(), node.Arguments );

        _ir.Emit( IROp.NewObj, _ir.AddOperand( node.Constructor ) );
        WriteBack( writeBacks );
    }

    private void LowerBlock( BlockExpression node )
    {
        var mark = PushScope( node.Variables );

        try
        {
            LowerBlockScope( node );
        }
        finally
        {
            PopScope( mark, node.Variables );
        }
    }

    private void LowerBlockScope( BlockExpression node )
    {
        // Declare block variables
        foreach ( var variable in node.Variables )
        {
            if ( IsCaptured( variable ) )
            {
                // Captured variable: allocate a StrongBox<T> local
                var strongBoxType = typeof( StrongBox<> ).MakeGenericType( variable.Type );
                var boxLocal = _ir.DeclareLocal( strongBoxType, $"$box_{variable.Name}" );
                _strongBoxLocalMap ??= new( 2 );
                _strongBoxLocalMap[variable] = boxLocal;

                // Emit: new StrongBox<T>() and store
                var ctor = strongBoxType.GetConstructor( Type.EmptyTypes )!;
                _ir.Emit( IROp.NewObj, _ir.AddOperand( ctor ) );
                _ir.Emit( IROp.StoreLocal, boxLocal );
            }
            else
            {
                var local = _ir.DeclareLocal( variable.Type, variable.Name );
                ( _localMap ??= new( 8 ) )[variable] = local;
            }
        }

        var openLabels = _openLabels?.Count ?? 0;

        DefineLabelsOf( node );

        // Lower all expressions in the block
        for ( var i = 0; i < node.Expressions.Count; i++ )
        {
            var isLast = i == node.Expressions.Count - 1;
            var expr = node.Expressions[i];

            if ( expr is LabelExpression label )
                _blockLabel = label;

            // Suppress the result value for:
            //   - any non-last Assign (result is immediately discarded)
            //   - the last Assign in a void block (result is not the block's return value)
            // This avoids the Dup that LowerAssign emits when needsResult=true, saving
            // the otherwise-redundant Dup + Pop pair.
            var suppressAssign = expr.NodeType == ExpressionType.Assign &&
                ( !isLast || node.Type == typeof( void ) );

            if ( suppressAssign )
            {
                _discardResult = true;
                LowerExpression( expr );
                _discardResult = false;
            }
            else
            {
                LowerExpression( expr );

                // All expressions except the last have their result discarded
                if ( !isLast && expr.Type != typeof( void ) )
                {
                    _ir.Emit( IROp.Pop );
                }
            }
        }

        // If the block has an explicit void type but the last non-Assign expression produces a value,
        // discard it so the stack stays balanced. (Assigns in void blocks are suppressed above.)
        var lastExpr = node.Expressions.Count > 0 ? node.Expressions[^1] : null;
        if ( node.Type == typeof( void ) && lastExpr != null
            && lastExpr.Type != typeof( void )
            && lastExpr.NodeType != ExpressionType.Assign )
        {
            _ir.Emit( IROp.Pop );
        }

        CloseLabels( openLabels );
    }

    private void LowerAssign( BinaryExpression node )
    {
        var needsResult = !_discardResult;

        // Reset _discardResult so that nested assignments used as the RHS correctly produce
        // a value on the stack. The outer discard decision is already captured in needsResult.
        _discardResult = false;

        // The left side must be a ParameterExpression (variable)
        if ( node.Left is ParameterExpression variable )
        {
            // Captured variable -- store through StrongBox<T>.Value
            if ( IsCaptured( variable ) && _strongBoxLocalMap?.ContainsKey( variable ) == true )
            {
                EmitStoreCapturedValue( variable, node.Right, needsResult );
                return;
            }

            // A by-ref parameter is a pointer, which the value is stored through
            if ( variable.IsByRef && _localMap?.ContainsKey( variable ) != true && _parameterMap.TryGetValue( variable, out var pointer ) )
            {
                _ir.Emit( IROp.LoadArg, pointer );
                LowerExpression( node.Right );
                EmitStore( needsResult, node.Right.Type, () => _ir.Emit( IROp.StoreObject, _ir.AddOperand( variable.Type ) ) );
                return;
            }

            LowerExpression( node.Right );

            if ( needsResult )
                _ir.Emit( IROp.Dup );

            if ( _localMap != null && _localMap.TryGetValue( variable, out var localIndex ) )
            {
                _ir.Emit( IROp.StoreLocal, localIndex );
            }
            else if ( _parameterMap.TryGetValue( variable, out var argIndex ) )
            {
                _ir.Emit( IROp.StoreArg, argIndex );
            }
            else
            {
                throw NotDeclared( variable );
            }
        }
        else if ( node.Left is MemberExpression member )
        {
            if ( member.Member is FieldInfo field )
            {
                if ( field.IsStatic )
                {
                    LowerExpression( node.Right );
                    if ( needsResult )
                        _ir.Emit( IROp.Dup );
                    _ir.Emit( IROp.StoreStaticField, _ir.AddOperand( field ) );
                }
                else
                {
                    LowerInstance( member.Expression! );
                    LowerExpression( node.Right );
                    EmitStore( needsResult, node.Right.Type, () => _ir.Emit( IROp.StoreField, _ir.AddOperand( field ) ) );
                }
            }
            else if ( member.Member is PropertyInfo property )
            {
                var setter = property.GetSetMethod( true )
                    ?? throw new InvalidOperationException( $"Property '{property.Name}' has no setter." );

                if ( !setter.IsStatic )
                    LowerInstance( member.Expression! );

                LowerExpression( node.Right );
                EmitStore( needsResult, node.Right.Type, () => EmitCall( member.Expression?.Type, setter ) );
            }
            else
            {
                throw new NotSupportedException( $"Cannot assign to member type {member.Member.GetType().Name}." );
            }
        }
        else if ( node.Left is IndexExpression indexExpr )
        {
            var instance = indexExpr.Object; // none for a static property

            if ( instance != null )
                LowerInstance( instance );

            foreach ( var arg in indexExpr.Arguments )
                LowerExpression( arg );

            LowerExpression( node.Right );

            EmitStore( needsResult, node.Right.Type, () =>
            {
                if ( indexExpr.Indexer != null )
                {
                    var setter = indexExpr.Indexer.GetSetMethod( true )
                        ?? throw new InvalidOperationException( $"Indexer '{indexExpr.Indexer.Name}' has no setter." );

                    EmitCall( instance?.Type, setter );
                }
                else if ( !instance!.Type.IsSZArray )
                {
                    // More than one dimension, or one that doesn't start at 0: call the runtime-generated Set(i1, i2, ..., value) method.
                    _ir.Emit( IROp.Call, _ir.AddOperand( instance.Type.GetMethod( "Set" )! ) );
                }
                else
                {
                    _ir.Emit( IROp.StoreElement, _ir.AddOperand( indexExpr.Type ) );
                }
            } );
        }
        else
        {
            throw new NotSupportedException( $"Cannot assign to {node.Left.NodeType}." );
        }
    }

    /// <summary>
    /// Stores the value on top of the stack, and leaves a copy of it there when the assignment
    /// is used as a value.
    /// </summary>
    private void EmitStore( bool needsResult, Type type, Action store )
    {
        if ( !needsResult )
        {
            store();
            return;
        }

        var temp = _ir.DeclareLocal( type, "$assigned" );

        _ir.Emit( IROp.Dup );
        _ir.Emit( IROp.StoreLocal, temp );
        store();
        _ir.Emit( IROp.LoadLocal, temp );
    }

    private void LowerDefault( DefaultExpression node )
    {
        if ( node.Type == typeof( void ) )
        {
            // Void default -- nothing to push
            return;
        }

        if ( !node.Type.IsValueType )
        {
            // Reference type default is null
            _ir.Emit( IROp.LoadNull );
        }
        else
        {
            // Value type default: CLR zeros locals on declaration,
            // so just declare a temp and load it.
            var temp = _ir.DeclareLocal( node.Type );
            _ir.Emit( IROp.LoadLocal, temp );
        }
    }

    /// <summary>
    /// Sets a local to its default. The CLR does so only once for each call, so that a local in
    /// a loop still has its value from the round before.
    /// </summary>
    private void ClearLocal( int local, Type type )
    {
        LowerDefault( Expression.Default( type ) );
        _ir.Emit( IROp.StoreLocal, local );
    }

    // --- Exception handling ---

    private void LowerTryCatch( TryExpression node )
    {
        // The runtime allows no exception block inside a filter

        if ( _regionStack != null && _regionStack.Contains( RegionKind.Filter ) )
            throw new InvalidOperationException( "A try expression can't be inside an exception filter." );

        var isVoid = node.Type == typeof( void );

        // For non-void try expressions, declare a temp to hold the result
        var resultLocal = -1;
        if ( !isVoid )
        {
            resultLocal = _ir.DeclareLocal( node.Type, "$tryResult" );
        }

        // Define the label for after EndTryCatch (leave target)
        var endLabel = _ir.DefineLabel();

        // Emit BeginTry
        _ir.Emit( IROp.BeginTry );

        // Lower try body
        PushRegion( RegionKind.Try );
        LowerExpression( node.Body );
        PopRegion();

        // Store result if non-void
        if ( !isVoid )
        {
            _ir.Emit( IROp.StoreLocal, resultLocal );
        }

        // Leave the try block
        _ir.Emit( IROp.Leave, endLabel );

        // Lower catch handlers
        foreach ( var handler in node.Handlers )
        {
            // The handler variable is scoped to the handler, so an outer binding of the
            // same instance is restored once the handler ends.
            IReadOnlyList<ParameterExpression> declared = handler.Variable != null ? [handler.Variable] : [];
            var handlerMark = PushScope( declared );

            if ( handler.Filter != null )
            {
                // Exception filter: emit BeginFilter, filter expression, then BeginFilteredCatch
                _ir.Emit( IROp.BeginFilter );

                // A filter block is offered every exception, whatever its type, so the clause's
                // own type is part of the filter: decline anything else without evaluating it.
                var matchLabel = _ir.DefineLabel();
                var decidedLabel = _ir.DefineLabel();

                _ir.Emit( IROp.IsInst, _ir.AddOperand( handler.Test ) );

                if ( handler.Variable != null )
                {
                    // The catch body reads the variable from here too
                    var exLocal = StoreExceptionVariable( handler.Variable );
                    _ir.Emit( IROp.LoadLocal, exLocal );
                }

                _ir.Emit( IROp.BranchTrue, matchLabel );
                _ir.EmitLoadConst( 0 );
                _ir.Emit( IROp.Branch, decidedLabel );
                _ir.MarkLabel( matchLabel );

                // Lower the filter expression (must evaluate to bool)
                PushRegion( RegionKind.Filter );
                LowerExpression( handler.Filter );
                PopRegion();

                _ir.MarkLabel( decidedLabel );

                // BeginFilteredCatch: transitions from filter to catch handler
                _ir.Emit( IROp.BeginFilteredCatch );

                // CLR pushes exception on stack again at catch entry; discard it
                _ir.Emit( IROp.Pop );
            }
            else
            {
                _ir.Emit( IROp.BeginCatch, _ir.AddOperand( handler.Test ) );

                if ( handler.Variable != null )
                {
                    StoreExceptionVariable( handler.Variable );
                }
                else
                {
                    // CLR pushes exception on stack at catch entry; discard it
                    _ir.Emit( IROp.Pop );
                }
            }

            // Lower handler body
            PushRegion( RegionKind.Catch );
            LowerExpression( handler.Body );
            PopRegion();

            // Store result if non-void
            if ( !isVoid )
            {
                _ir.Emit( IROp.StoreLocal, resultLocal );
            }

            // Leave the catch block
            _ir.Emit( IROp.Leave, endLabel );

            PopScope( handlerMark, declared );
        }

        // Lower finally block
        if ( node.Finally != null )
        {
            _ir.Emit( IROp.BeginFinally );
            PushRegion( RegionKind.Finally );
            LowerExpression( node.Finally );
            PopRegion();
            if ( node.Finally.Type != typeof( void ) )
            {
                _ir.Emit( IROp.Pop );
            }
            // endfinally is handled by ILGenerator at EndExceptionBlock
        }

        // Lower fault block
        if ( node.Fault != null )
        {
            _ir.Emit( IROp.BeginFault );
            PushRegion( RegionKind.Fault );
            LowerExpression( node.Fault );
            PopRegion();
            if ( node.Fault.Type != typeof( void ) )
            {
                _ir.Emit( IROp.Pop );
            }
        }

        // Emit EndTryCatch
        _ir.Emit( IROp.EndTryCatch );

        // Mark the end label (leave target)
        _ir.MarkLabel( endLabel );

        // Load result if non-void
        if ( !isVoid )
        {
            _ir.Emit( IROp.LoadLocal, resultLocal );
        }
    }

    // Declares the variable of a catch clause and gives it the exception on the stack. One
    // that a nested lambda uses lives in a StrongBox, like any other captured variable.

    private int StoreExceptionVariable( ParameterExpression variable )
    {
        var exLocal = _ir.DeclareLocal( variable.Type, variable.Name );
        ( _localMap ??= new( 8 ) )[variable] = exLocal;
        _ir.Emit( IROp.StoreLocal, exLocal );

        if ( !IsCaptured( variable ) )
            return exLocal;

        var strongBoxType = typeof( StrongBox<> ).MakeGenericType( variable.Type );
        var boxLocal = _ir.DeclareLocal( strongBoxType, $"$box_{variable.Name}" );
        ( _strongBoxLocalMap ??= new( 2 ) )[variable] = boxLocal;

        _ir.Emit( IROp.LoadLocal, exLocal );
        _ir.Emit( IROp.NewObj, _ir.AddOperand( strongBoxType.GetConstructor( [variable.Type] )! ) );
        _ir.Emit( IROp.StoreLocal, boxLocal );

        return exLocal;
    }

    private void LowerThrow( UnaryExpression node )
    {
        if ( node.Operand != null )
        {
            LowerExpression( node.Operand );
            _ir.Emit( IROp.Throw );
        }
        else
        {
            // Rethrow (throw without operand inside catch). Emitting this anywhere else
            // produces IL the runtime rejects, so refuse the tree rather than the JIT.

            if ( !InsideCatchHandler() )
                throw new InvalidOperationException( "Rethrow statement is valid only inside a Catch block." );

            _ir.Emit( IROp.Rethrow );
        }
    }

    // --- Goto / Label ---

    private int GetOrCreateLabel( LabelTarget target )
    {
        _labelMap ??= new( 4 );

        if ( !_labelMap.TryGetValue( target, out var known ) )
            _labelMap[target] = known = (_ir.DefineLabel(), false);

        return known.Label;
    }

    /// <summary>
    /// Gives the label for a place that defines the target. The same target can be defined again, where
    /// the first place is out of scope, so a label that has its place already is replaced by a new one.
    /// </summary>
    private int DefineLabel( LabelTarget target )
    {
        if ( _labelMap != null && _labelMap.TryGetValue( target, out var known ) && known.IsMarked )
            _labelMap.Remove( target );

        return GetOrCreateLabel( target );
    }

    // The labels directly in a block can be jumped to from anywhere in it, so they are defined on
    // the way in. A jump to an earlier place with the same target would otherwise be taken.

    private void DefineLabelsOf( Expression? node )
    {
        if ( node is not BlockExpression block )
            return;

        for ( var i = 0; i < block.Expressions.Count; i++ )
        {
            if ( block.Expressions[i] is LabelExpression label )
            {
                DefineLabel( label.Target );
                OpenLabel( label.Target );
            }
        }
    }

    // More open labels than this are not worth a search for each jump

    private const int MaxOpenLabels = 32;

    private void OpenLabel( LabelTarget target )
    {
        _openLabels ??= new( 4 );

        if ( _openLabels.Count > MaxOpenLabels )
            _hasUnusualJump = true;

        for ( var i = 0; i < _openLabels.Count && !_hasUnusualJump; i++ )
            _hasUnusualJump = _openLabels[i] == target;

        _openLabels.Add( target );
    }

    private void CloseLabels( int count )
    {
        if ( _openLabels != null && _openLabels.Count > count )
            _openLabels.RemoveRange( count, _openLabels.Count - count );
    }

    private bool IsOpenLabel( LabelTarget target )
    {
        if ( _openLabels == null )
            return false;

        for ( var i = _openLabels.Count - 1; i >= 0 && _openLabels[i] != null; i-- )
        {
            if ( _openLabels[i] == target )
                return true;
        }

        return false;
    }

    private void MarkLabel( LabelTarget target, int label )
    {
        _ir.MarkLabel( label );
        _labelMap![target] = (label, true);
    }

    /// <summary>
    /// Lowers the body of a lambda that runs in place. It has labels of its own, and may be here twice.
    /// </summary>
    private void LowerInlinedBody( Expression body )
    {
        var (labels, values, open) = (_labelMap, _labelValueLocalMap, _openLabels);
        (_labelMap, _labelValueLocalMap, _openLabels) = (null, null, null);

        LowerExpression( body );

        (_labelMap, _labelValueLocalMap, _openLabels) = (labels, values, open);
    }

    private int GetOrCreateLabelValueLocal( LabelTarget target )
    {
        _labelValueLocalMap ??= new( 4 );
        if ( !_labelValueLocalMap.TryGetValue( target, out var localIndex ) )
        {
            localIndex = _ir.DeclareLocal( target.Type, $"$label_{target.Name}" );
            _labelValueLocalMap[target] = localIndex;
        }
        return localIndex;
    }

    private void LowerGoto( GotoExpression node )
    {
        if ( !_hasUnusualJump && !IsOpenLabel( node.Target ) )
            _hasUnusualJump = true;

        var labelIndex = GetOrCreateLabel( node.Target );

        // If the goto carries a value, store it in the label's value local. A void label has no use for it.
        if ( node.Value != null )
        {
            LowerExpression( node.Value );

            if ( node.Target.Type != typeof( void ) )
                _ir.Emit( IROp.StoreLocal, GetOrCreateLabelValueLocal( node.Target ) );
            else if ( node.Value.Type != typeof( void ) )
                _ir.Emit( IROp.Pop );
        }

        if ( _stackMayHoldValues )
            _ir.Emit( IROp.ClearStack );

        // Emit branch (or leave if inside try/catch -- StackSpillPass handles this)
        _ir.Emit( IROp.Branch, labelIndex );
    }

    private void LowerLabel( LabelExpression node )
    {
        // A block opens the labels directly in it. Any other place for a label is unusual.

        if ( _blockLabel != node )
            _hasUnusualJump = true;

        _blockLabel = null;

        var labelIndex = DefineLabel( node.Target );

        if ( node.Target.Type != typeof( void ) )
        {
            var valueLocal = GetOrCreateLabelValueLocal( node.Target );

            if ( node.DefaultValue != null )
            {
                // Store the default value for the fallthrough path.
                // Goto arrivals branch past this to the label mark point.
                LowerExpression( node.DefaultValue );
                _ir.Emit( IROp.StoreLocal, valueLocal );
            }

            // Mark the label (Goto targets arrive here, skipping default store)
            MarkLabel( node.Target, labelIndex );

            // Load the value
            _ir.Emit( IROp.LoadLocal, valueLocal );
        }
        else
        {
            // Void label -- the default still runs on the fallthrough path, for what it does
            if ( node.DefaultValue != null )
            {
                LowerExpression( node.DefaultValue );

                if ( node.DefaultValue.Type != typeof( void ) )
                    _ir.Emit( IROp.Pop );
            }

            MarkLabel( node.Target, labelIndex );
        }
    }

    // --- Loop ---

    private void LowerLoop( LoopExpression node )
    {
        var openLabels = _openLabels?.Count ?? 0;

        // Allocate labels for continue (top of loop) and break (after loop)
        int continueLabel;
        if ( node.ContinueLabel != null )
        {
            continueLabel = DefineLabel( node.ContinueLabel );
            OpenLabel( node.ContinueLabel );
        }
        else
        {
            continueLabel = _ir.DefineLabel();
        }

        int breakLabel;
        if ( node.BreakLabel != null )
        {
            breakLabel = DefineLabel( node.BreakLabel );
            OpenLabel( node.BreakLabel );
        }
        else
        {
            breakLabel = _ir.DefineLabel();
        }

        // continueLabel:
        if ( node.ContinueLabel != null )
            MarkLabel( node.ContinueLabel, continueLabel );
        else
            _ir.MarkLabel( continueLabel );

        // Lower body
        LowerExpression( node.Body );

        // If body produces a value, discard it
        if ( node.Body.Type != typeof( void ) )
        {
            _ir.Emit( IROp.Pop );
        }

        CloseLabels( openLabels );

        // Branch back to continue label
        _ir.Emit( IROp.Branch, continueLabel );

        // breakLabel:
        if ( node.BreakLabel != null )
            MarkLabel( node.BreakLabel, breakLabel );
        else
            _ir.MarkLabel( breakLabel );

        // If the loop has a non-void break label, load the value
        if ( node.BreakLabel != null && node.BreakLabel.Type != typeof( void ) )
        {
            var valueLocal = GetOrCreateLabelValueLocal( node.BreakLabel );
            _ir.Emit( IROp.LoadLocal, valueLocal );
        }
    }

    // --- Switch ---

    private void LowerSwitch( SwitchExpression node )
    {
        var isVoid = node.Type == typeof( void );

        var openLabels = _openLabels?.Count ?? 0;

        // One case can jump to a label in another

        foreach ( var switchCase in node.Cases )
            DefineLabelsOf( switchCase.Body );

        DefineLabelsOf( node.DefaultBody );

        // Lower the switch value and store in a temp
        LowerExpression( node.SwitchValue );
        var switchValueLocal = _ir.DeclareLocal( node.SwitchValue.Type, "$switchValue" );
        _ir.Emit( IROp.StoreLocal, switchValueLocal );

        var endLabel = _ir.DefineLabel();
        var caseLabels = new int[node.Cases.Count];
        for ( var i = 0; i < node.Cases.Count; i++ )
        {
            caseLabels[i] = _ir.DefineLabel();
        }

        var defaultLabel = node.DefaultBody != null ? _ir.DefineLabel() : endLabel;

        // Try to emit a CIL switch jump table for dense integer cases
        if ( TryEmitSwitchJumpTable( node, switchValueLocal, caseLabels, defaultLabel ) )
        {
            // Jump table emitted successfully; fall through to case bodies below
        }
        else
        {
            // Emit sequential test conditions (fallback)

            // Nullables are not compared by one instruction, and a comparison method may take
            // the values inside them. An Equal node knows how to do both.

            // It also knows a comparison method that takes a reference.

            ParameterExpression? heldValue = null;

            if ( Nullable.GetUnderlyingType( node.SwitchValue.Type ) != null || TakesReference( node.Comparison ) )
            {
                heldValue = Expression.Variable( node.SwitchValue.Type, "$switchValue" );
                ( _localMap ??= new( 8 ) )[heldValue] = switchValueLocal;
            }

            for ( var i = 0; i < node.Cases.Count; i++ )
            {
                var switchCase = node.Cases[i];

                foreach ( var testValue in switchCase.TestValues )
                {
                    if ( heldValue != null )
                    {
                        LowerExpression( Expression.Equal( heldValue, testValue, false, node.Comparison ) );
                        _ir.Emit( IROp.BranchTrue, caseLabels[i] );
                        continue;
                    }

                    _ir.Emit( IROp.LoadLocal, switchValueLocal );

                    var mayHoldValues = _stackMayHoldValues;
                    _stackMayHoldValues = true;
                    LowerExpression( testValue );
                    _stackMayHoldValues = mayHoldValues;

                    if ( node.Comparison != null )
                    {
                        // Use custom comparison method
                        _ir.Emit( IROp.Call, _ir.AddOperand( node.Comparison ) );
                    }
                    else
                    {
                        _ir.Emit( IROp.Ceq );
                    }

                    _ir.Emit( IROp.BranchTrue, caseLabels[i] );
                }
            }

            // Branch to default or end
            _ir.Emit( IROp.Branch, defaultLabel );
        }

        // Emit case bodies — non-void arms leave their result on the stack
        // at endLabel (same pattern as LowerConditional).
        for ( var i = 0; i < node.Cases.Count; i++ )
        {
            _ir.MarkLabel( caseLabels[i] );
            LowerExpression( node.Cases[i].Body );

            if ( isVoid && node.Cases[i].Body.Type != typeof( void ) )
            {
                _ir.Emit( IROp.Pop );
            }
            else if ( !isVoid && node.Cases[i].Body.Type == typeof( void ) )
            {
                LowerDefault( Expression.Default( node.Type ) );
            }

            _ir.Emit( IROp.Branch, endLabel );
        }

        // Default body
        if ( node.DefaultBody != null )
        {
            _ir.MarkLabel( defaultLabel );
            LowerExpression( node.DefaultBody );

            if ( isVoid && node.DefaultBody.Type != typeof( void ) )
            {
                _ir.Emit( IROp.Pop );
            }

            _ir.Emit( IROp.Branch, endLabel );
        }

        CloseLabels( openLabels );

        _ir.MarkLabel( endLabel );
        // Non-void: result is on the stack from whichever arm was taken.
    }

    private static bool TakesReference( MethodInfo? method )
    {
        if ( method != null )
        {
            foreach ( var parameter in method.GetParameters() )
            {
                if ( parameter.ParameterType.IsByRef )
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Try to emit a CIL switch jump table for dense integer case values.
    /// Returns false if the switch is not eligible (custom comparison, non-int values, sparse range).
    /// </summary>
    private bool TryEmitSwitchJumpTable(
        SwitchExpression node,
        int switchValueLocal,
        int[] caseLabels,
        int defaultLabel )
    {
        // Jump tables require default equality (no custom comparison)
        if ( node.Comparison != null )
            return false;

        // Switch value must be an integer that the switch instruction takes, or an enum of one.
        // An enum can have a 64-bit type, which it does not.
        if ( Type.GetTypeCode( node.SwitchValue.Type ) is not ( TypeCode.Int32 or TypeCode.UInt32
            or TypeCode.Int16 or TypeCode.UInt16 or TypeCode.Byte or TypeCode.SByte ) )
            return false;

        // Collect all test values as integers and map to case labels
        var valueToCase = new Dictionary<int, int>( node.Cases.Count ); // value -> caseLabels index

        for ( var i = 0; i < node.Cases.Count; i++ )
        {
            foreach ( var testValue in node.Cases[i].TestValues )
            {
                if ( testValue is not ConstantExpression constExpr )
                    return false;

                int intValue;
                try
                {
                    intValue = Convert.ToInt32( constExpr.Value );
                }
                catch
                {
                    return false;
                }

                valueToCase.TryAdd( intValue, i ); // the first case that matches runs
            }
        }

        if ( valueToCase.Count < 2 )
            return false; // not worth a jump table for 0-1 cases

        var min = int.MaxValue;
        var max = int.MinValue;
        foreach ( var key in valueToCase.Keys )
        {
            if ( key < min ) min = key;
            if ( key > max ) max = key;
        }

        var tableSize = (long) max - min + 1;

        // Density check: table must be at most 2x the number of cases, and not too large
        if ( tableSize > valueToCase.Count * 2 || tableSize > 256 )
            return false;

        // Build the jump table: for each slot, map to case label or default
        var jumpTable = new int[(int) tableSize];
        for ( var j = 0; j < jumpTable.Length; j++ )
        {
            jumpTable[j] = valueToCase.TryGetValue( min + j, out var caseIdx )
                ? caseLabels[caseIdx]
                : defaultLabel;
        }

        // Emit: load switch value, subtract min offset, switch, branch to default
        _ir.Emit( IROp.LoadLocal, switchValueLocal );

        if ( min != 0 )
        {
            _ir.EmitLoadConst( min );
            _ir.Emit( IROp.Sub );
        }

        _ir.Emit( IROp.Switch, _ir.AddOperand( jumpTable ) );
        _ir.Emit( IROp.Branch, defaultLabel );

        return true;
    }

    // --- Array operations ---

    private void LowerNewArrayInit( NewArrayExpression node )
    {
        var elementType = node.Type.GetElementType()!;

        // Push array length
        _ir.EmitLoadConst( node.Expressions.Count );

        // newarr elementType
        _ir.Emit( IROp.NewArray, _ir.AddOperand( elementType ) );

        // For each element: dup, ldc.i4 index, lower element, stelem
        for ( var i = 0; i < node.Expressions.Count; i++ )
        {
            _ir.Emit( IROp.Dup );
            _ir.EmitLoadConst( i );
            LowerExpression( node.Expressions[i] );
            _ir.Emit( IROp.StoreElement, _ir.AddOperand( elementType ) );
        }
    }

    private void LowerNewArrayBounds( NewArrayExpression node )
    {
        // A size can have any whole number type, nullable or not. IL takes an int.

        foreach ( var size in node.Expressions )
            LowerExpression( size.Type == typeof( int ) ? size : Expression.ConvertChecked( size, typeof( int ) ) );

        if ( node.Type.IsSZArray )
        {
            _ir.Emit( IROp.NewArray, _ir.AddOperand( node.Type.GetElementType()! ) );
            return;
        }

        // An array with more dimensions has a constructor that takes the size of each

        var sizes = new Type[node.Expressions.Count];
        Array.Fill( sizes, typeof( int ) );

        _ir.Emit( IROp.NewObj, _ir.AddOperand( node.Type.GetConstructor( sizes )! ) );
    }

    private void LowerArrayIndex( BinaryExpression node )
    {
        // Lower array, lower index, ldelem
        LowerExpression( node.Left );
        LowerExpression( node.Right );
        EmitLoadElement( node.Left.Type, node.Type );
    }

    // IL's own instructions are for arrays with one dimension that starts at 0. Any other array has
    // methods that the runtime makes for it.

    private void EmitLoadElement( Type arrayType, Type elementType )
    {
        if ( arrayType.IsSZArray )
            _ir.Emit( IROp.LoadElement, _ir.AddOperand( elementType ) );
        else
            _ir.Emit( IROp.Call, _ir.AddOperand( arrayType.GetMethod( "Get" )! ) );
    }

    private void LowerArrayLength( UnaryExpression node )
    {
        LowerExpression( node.Operand );
        _ir.Emit( IROp.LoadArrayLength );
    }

    // --- Index expression (indexer or array access) ---

    private void LowerIndex( IndexExpression node )
    {
        if ( node.Object != null ) // none for a static property
            LowerInstance( node.Object );

        foreach ( var arg in node.Arguments )
        {
            LowerExpression( arg );
        }

        if ( node.Indexer != null )
        {
            // Indexer property access -- call the getter
            var getter = node.Indexer.GetGetMethod( true )
                ?? throw new InvalidOperationException( $"Indexer '{node.Indexer.Name}' has no getter." );

            EmitCall( node.Object?.Type, getter );
        }
        else
        {
            EmitLoadElement( node.Object!.Type, node.Type );
        }
    }

    // --- ListInit ---

    private void LowerListInit( ListInitExpression node )
    {
        var type = node.Type;
        var local = LowerInitialized( node.NewExpression );

        LowerInitializers( type, node.Initializers );
        EndInitialized( type, local );
    }

    // An initializer works on the new object while it stays on the stack. A value type is held
    // in a local, and its address takes the object's place.

    private int LowerInitialized( NewExpression node )
    {
        LowerNewObject( node );

        if ( !node.Type.IsValueType )
            return -1;

        var local = _ir.DeclareLocal( node.Type, "$new" );
        _ir.Emit( IROp.StoreLocal, local );
        _ir.Emit( IROp.LoadAddress, local );

        return local;
    }

    private void EndInitialized( Type type, int local )
    {
        if ( !type.IsValueType )
            return;

        _ir.Emit( IROp.Pop );
        _ir.Emit( IROp.LoadLocal, local );
    }

    private void LowerInitializers( Type type, IReadOnlyList<ElementInit> initializers )
    {
        foreach ( var initializer in initializers )
        {
            if ( !initializer.AddMethod.IsStatic )
                _ir.Emit( IROp.Dup );

            var writeBacks = LowerArguments( initializer.AddMethod.GetParameters(), initializer.Arguments );

            EmitCall( type, initializer.AddMethod );

            // Most Add methods return void, but some, like HashSet.Add, return a value
            if ( initializer.AddMethod.ReturnType != typeof( void ) )
                _ir.Emit( IROp.Pop );

            WriteBack( writeBacks );
        }
    }

    // --- MemberInit ---

    private void LowerMemberInit( MemberInitExpression node )
    {
        var type = node.Type;
        var local = LowerInitialized( node.NewExpression );

        foreach ( var binding in node.Bindings )
            LowerMemberBinding( type, binding );

        EndInitialized( type, local );
    }

    private void LowerMemberBinding( Type type, MemberBinding binding )
    {
        if ( !IsStatic( binding.Member ) ) // it takes no object
            _ir.Emit( IROp.Dup );

        switch ( binding )
        {
            case MemberAssignment assignment:
                LowerExpression( assignment.Expression );

                if ( assignment.Member is FieldInfo field )
                {
                    _ir.Emit( field.IsStatic ? IROp.StoreStaticField : IROp.StoreField, _ir.AddOperand( field ) );
                }
                else if ( assignment.Member is PropertyInfo property )
                {
                    var setter = property.GetSetMethod( true )
                        ?? throw new InvalidOperationException( $"Property '{property.Name}' has no setter." );

                    EmitCall( type, setter );
                }
                break;

            case MemberListBinding listBinding:
                LowerInitializers( LowerBoundMember( type, listBinding.Member ), listBinding.Initializers );
                _ir.Emit( IROp.Pop );
                break;

            case MemberMemberBinding memberBinding:
                var memberType = LowerBoundMember( type, memberBinding.Member );

                foreach ( var innerBinding in memberBinding.Bindings )
                    LowerMemberBinding( memberType, innerBinding );

                _ir.Emit( IROp.Pop );
                break;

            default:
                throw new NotSupportedException( $"Member binding type {binding.BindingType} is not supported." );
        }
    }

    private static bool IsStatic( MemberInfo member ) => member switch
    {
        FieldInfo field => field.IsStatic,
        PropertyInfo property => ( property.GetGetMethod( true ) ?? property.GetSetMethod( true ) )!.IsStatic,
        _ => false
    };

    // Replaces the object on the stack with one of its members, which the bindings inside work on.
    // A static member needs no object there.

    private Type LowerBoundMember( Type type, MemberInfo member )
    {
        if ( member is FieldInfo field )
        {
            var isValue = field.FieldType.IsValueType;

            _ir.Emit( field.IsStatic
                ? isValue ? IROp.LoadStaticFieldAddress : IROp.LoadStaticField
                : isValue ? IROp.LoadFieldAddress : IROp.LoadField, _ir.AddOperand( field ) );

            return field.FieldType;
        }

        var property = (PropertyInfo) member;

        // A property gives a copy, so what the bindings set would be lost
        if ( property.PropertyType.IsValueType )
            throw new InvalidOperationException( $"Cannot initialize the members of property '{property.Name}', because its type is a value type." );

        EmitCall( type, property.GetGetMethod( true )! );
        return property.PropertyType;
    }

    // --- Coalesce (null coalescing ??) ---

    private void LowerCoalesce( BinaryExpression node )
    {
        // Method-based coalescing
        if ( node.Method != null )
        {
            LowerOperator( node.Method, node.Left, node.Right );
            return;
        }

        if ( node.Conversion != null )
        {
            LowerExpression( ConversionInliner.Inline( node ) );
            return;
        }

        // The right side can be converted too: int? ?? short is an int

        var right = node.Right.Type.IsValueType && node.Right.Type != node.Type
            ? Widen( node.Right, node.Type )
            : node.Right;

        var leftUnderlying = Nullable.GetUnderlyingType( node.Left.Type );

        if ( leftUnderlying != null && node.Type != leftUnderlying )
        {
            // The result is not the plain value on the left: int? ?? int? is an int?, and int? ?? long is a long

            var left = Expression.Variable( node.Left.Type, "$left" );

            LowerExpression( Expression.Block(
                [left],
                Expression.Assign( left, node.Left ),
                Expression.Condition( Expression.Property( left, "HasValue" ), left.Type == node.Type ? left : Widen( left, node.Type ), right, node.Type ) ) );
            return;
        }

        var endLabel = _ir.DefineLabel();
        var leftType = node.Left.Type;

        if ( leftType.IsValueType && Nullable.GetUnderlyingType( leftType ) != null )
        {
            // Nullable value type: check HasValue. Must store to a local to call address-based HasValue/Value.
            var useRightLabel = _ir.DefineLabel();
            var resultLocal = _ir.DeclareLocal( node.Type, "$coalesce" );
            var leftLocal = _ir.DeclareLocal( leftType, "$coalesceLeft" );

            LowerExpression( node.Left );
            _ir.Emit( IROp.StoreLocal, leftLocal );

            // Call HasValue
            _ir.Emit( IROp.LoadAddress, leftLocal );
            var hasValueGetter = leftType.GetProperty( "HasValue" )!.GetGetMethod()!;
            _ir.Emit( IROp.Call, _ir.AddOperand( hasValueGetter ) );
            _ir.Emit( IROp.BranchFalse, useRightLabel );

            // Has value -- get the underlying value
            _ir.Emit( IROp.LoadAddress, leftLocal );
            var getValueGetter = leftType.GetProperty( "Value" )!.GetGetMethod()!;
            _ir.Emit( IROp.Call, _ir.AddOperand( getValueGetter ) );

            _ir.Emit( IROp.StoreLocal, resultLocal );
            _ir.Emit( IROp.Branch, endLabel );

            _ir.MarkLabel( useRightLabel );
            LowerExpression( right );
            _ir.Emit( IROp.StoreLocal, resultLocal );

            _ir.MarkLabel( endLabel );
            _ir.Emit( IROp.LoadLocal, resultLocal );
        }
        else
        {
            // Reference type: Dup + branch to avoid temp locals.
            // Both paths leave their result on the stack at endLabel.
            LowerExpression( node.Left );
            _ir.Emit( IROp.Dup );                           // [left, left]

            // BranchTrue leaves left on the stack when it is not null.
            _ir.Emit( IROp.BranchTrue, endLabel );      // non-null → [left], jump to end
            _ir.Emit( IROp.Pop );                       // null → discard [left_null]
            LowerExpression( right );
            _ir.MarkLabel( endLabel );
        }
    }

    // One side of a ?? as the type of the result. An enum goes to a decimal as the number it holds,
    // because Expression.Convert has no conversion between the two.

    private static Expression Widen( Expression value, Type type )
    {
        var underlying = Nullable.GetUnderlyingType( value.Type );
        var enumType = underlying ?? value.Type;

        if ( enumType.IsEnum && ( Nullable.GetUnderlyingType( type ) ?? type ) == typeof( decimal ) )
        {
            var number = Enum.GetUnderlyingType( enumType );
            value = Expression.Convert( value, underlying == null ? number : typeof( Nullable<> ).MakeGenericType( number ) );
        }

        return Expression.Convert( value, type );
    }

    // --- TypeEqual (exact type match) ---

    private void LowerTypeEqual( TypeBinaryExpression node )
    {
        // A nullable is the type that it holds, on both sides, because that is what its box is

        var type = node.Expression.Type;
        var typeOperand = Nullable.GetUnderlyingType( node.TypeOperand ) ?? node.TypeOperand;
        var underlying = Nullable.GetUnderlyingType( type );

        if ( underlying != null && underlying == typeOperand )
        {
            LowerExpression( Expression.Property( node.Expression, "HasValue" ) );
            return;
        }

        // The type of a value, or of nothing, is known here

        if ( type.IsValueType )
        {
            LowerKnown( node.Expression, type == typeOperand );
            return;
        }

        // value != null && value.GetType() == typeof(T)

        var value = _ir.DeclareLocal( type, "$typed" );
        var isNull = _ir.DefineLabel();
        var end = _ir.DefineLabel();

        LowerExpression( node.Expression );
        _ir.Emit( IROp.StoreLocal, value );
        _ir.Emit( IROp.LoadLocal, value );
        _ir.Emit( IROp.BranchFalse, isNull );
        _ir.Emit( IROp.LoadLocal, value );

        // Call object.GetType()
        var getTypeMethod = typeof( object ).GetMethod( nameof( object.GetType ) )!;
        _ir.Emit( IROp.CallVirt, _ir.AddOperand( getTypeMethod ) );

        // Load the Type via ldtoken + Type.GetTypeFromHandle (embeddable in IL)
        _ir.Emit( IROp.LoadToken, _ir.AddOperand( typeOperand ) );
        var getTypeFromHandle = typeof( Type ).GetMethod( nameof( Type.GetTypeFromHandle ) )!;
        _ir.Emit( IROp.Call, _ir.AddOperand( getTypeFromHandle ) );

        // Compare
        _ir.Emit( IROp.Ceq );
        _ir.Emit( IROp.Branch, end );

        _ir.MarkLabel( isNull );
        _ir.EmitLoadConst( 0 );
        _ir.MarkLabel( end );
    }

    // The answer to a type test that doesn't need the value. The value can still do something.

    private void LowerKnown( Expression value, bool answer )
        => LowerExpression( Expression.Block( value, Expression.Constant( answer ) ) );

    // --- Quote ---

    private void LowerQuote( UnaryExpression node )
    {
        if ( _nestedMethods != null )
            throw new NotSupportedException( "An expression tree can't be written to a method. Use Compile() for in-memory compilation." );

        // Quote wraps an expression tree as data.
        // Store the inner expression as a non-embeddable constant.
        var captures = FindCaptures( (LambdaExpression) node.Operand );

        if ( captures.Count == 0 )
        {
            _ir.EmitLoadConst( node.Operand, node.Type );
            return;
        }

        // Each run has boxes of its own, so the tree gets them when it runs

        _ir.EmitLoadConst( node.Operand, typeof( Expression ) );
        _ir.EmitLoadConst( captures.ToArray(), typeof( ParameterExpression[] ) );

        _ir.EmitLoadConst( captures.Count );
        _ir.Emit( IROp.NewArray, _ir.AddOperand( typeof( IStrongBox ) ) );

        for ( var i = 0; i < captures.Count; i++ )
        {
            _ir.Emit( IROp.Dup );
            _ir.EmitLoadConst( i );
            _ir.Emit( IROp.LoadLocal, _strongBoxLocalMap![captures[i]] );
            _ir.Emit( IROp.StoreElement, _ir.AddOperand( typeof( IStrongBox ) ) );
        }

        _ir.Emit( IROp.Call, _ir.AddOperand( typeof( RuntimeVariablesHelper ).GetMethod( nameof( RuntimeVariablesHelper.ShareVariables ) )! ) );
        _ir.Emit( IROp.CastClass, _ir.AddOperand( node.Type ) );
    }

    // --- Power ---

    private void LowerPower( BinaryExpression node )
    {
        // Nullable operands must go through the lifted null-propagation path.
        // LowerLiftedArithmetic will extract underlying values, call Math.Pow, then wrap.
        var leftUnderlying = Nullable.GetUnderlyingType( node.Left.Type );
        if ( leftUnderlying != null && ( node.IsLifted || node.Method == null ) )
        {
            LowerLiftedBinary( node, leftUnderlying );
            return;
        }

        if ( node.Method != null )
        {
            LowerOperator( node.Method, node.Left, node.Right );
            return;
        }

        LowerExpression( node.Left );
        LowerExpression( node.Right );

        var mathPow = typeof( Math ).GetMethod( nameof( Math.Pow ), [typeof( double ), typeof( double )] )!;
        _ir.Emit( IROp.Call, _ir.AddOperand( mathPow ) );
    }

    // --- Unbox ---

    private void LowerUnbox( UnaryExpression node )
    {
        LowerExpression( node.Operand );
        _ir.Emit( IROp.UnboxAny, _ir.AddOperand( node.Type ) );
    }

    // --- RuntimeVariables ---

    private void LowerRuntimeVariables( RuntimeVariablesExpression node )
    {
        var variables = node.Variables;
        var count = variables.Count;

        // Create IStrongBox[] array
        _ir.EmitLoadConst( count );
        _ir.Emit( IROp.NewArray, _ir.AddOperand( typeof( IStrongBox ) ) );

        // Store each variable's StrongBox into the array
        for ( var i = 0; i < count; i++ )
        {
            _ir.Emit( IROp.Dup ); // keep array reference on stack
            _ir.EmitLoadConst( i );

            // Load the StrongBox local for this variable
            _ir.Emit( IROp.LoadLocal, BoxOf( variables[i] ) );

            _ir.Emit( IROp.StoreElement, _ir.AddOperand( typeof( IStrongBox ) ) );
        }

        // Call RuntimeVariablesHelper.Create(IStrongBox[]) → IRuntimeVariables
        var createMethod = typeof( RuntimeVariablesHelper ).GetMethod(
            nameof( RuntimeVariablesHelper.Create ),
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public )!;
        _ir.Emit( IROp.Call, _ir.AddOperand( createMethod ) );
    }

    // --- Lambda / Invoke (Phase 3: Closures) ---

    /// <summary>
    /// Emit code to load a captured variable's value through its StrongBox&lt;T&gt;.
    /// Stack effect: pushes the value of the captured variable.
    /// </summary>
    private void EmitLoadCapturedValue( ParameterExpression variable )
    {
        var boxLocal = _strongBoxLocalMap![variable];
        var valueField = StrongBoxType( variable.Type ).GetField( "Value" )!;

        _ir.Emit( IROp.LoadLocal, boxLocal );
        _ir.Emit( IROp.LoadField, _ir.AddOperand( valueField ) );

        if ( variable.Type is TypeBuilder )
            _ir.Emit( IROp.CastClass, _ir.AddOperand( variable.Type ) );
    }

    /// <summary>
    /// Emit code to store a value into a captured variable through its StrongBox&lt;T&gt;.
    /// The right-hand side expression is lowered and the result is dup'd so the
    /// assignment expression still has a value on the stack.
    /// </summary>
    private void EmitStoreCapturedValue( ParameterExpression variable, Expression rightSide, bool needsResult = true )
    {
        var boxLocal = _strongBoxLocalMap![variable];
        var strongBoxType = typeof( StrongBox<> ).MakeGenericType( variable.Type );
        var valueField = strongBoxType.GetField( "Value" )!;

        _ir.Emit( IROp.LoadLocal, boxLocal );
        LowerExpression( rightSide );

        if ( needsResult )
        {
            // Need the result: use temp to preserve value across stfld
            var tempLocal = _ir.DeclareLocal( variable.Type, $"$temp_{variable.Name}" );
            _ir.Emit( IROp.Dup );
            _ir.Emit( IROp.StoreLocal, tempLocal );
            _ir.Emit( IROp.StoreField, _ir.AddOperand( valueField ) );
            _ir.Emit( IROp.LoadLocal, tempLocal );
        }
        else
        {
            // Statement position: just store, no result needed
            _ir.Emit( IROp.StoreField, _ir.AddOperand( valueField ) );
        }
    }

    /// <summary>
    /// Lower a nested lambda expression. For lambdas without captures, compile
    /// directly with the System compiler and push on stack. For lambdas with
    /// captures, build a binder delegate that partially applies the StrongBox
    /// locals to produce a correctly-typed delegate at runtime.
    /// </summary>
    private void LowerNestedLambda( LambdaExpression nestedLambda )
    {
        if ( _nestedMethods != null )
        {
            LowerNestedMethod( nestedLambda );
            return;
        }

        // Ensure closure info is prepared (shared with LowerInvoke)
        var closureInfo = GetOrBuildClosureInfo( nestedLambda );

        if ( closureInfo == null )
        {
            // No captures -- compile directly
            var compiledDelegate = _nestedCompiler != null ? _nestedCompiler( nestedLambda ) : nestedLambda.Compile();
            _ir.EmitLoadConst( compiledDelegate );
        }
        else
        {
            // Has captures -- this lambda is used as a value (not via Invoke).
            // Build a "binder" delegate that takes StrongBox locals and returns
            // a correctly-typed delegate.
            //
            // Example: inner = Func<int, StrongBox<int>, int>
            //   binder = Func<StrongBox<int>, Func<int, int>>
            //     = (box) => (x) => inner(x, box)
            //
            // At runtime: load binder, load StrongBox locals, invoke binder.
            var binder = BuildClosureBinder( nestedLambda, closureInfo );

            // Load the binder delegate
            _ir.EmitLoadConst( binder );

            // Load each StrongBox local as arguments to the binder
            foreach ( var capture in closureInfo.Captures )
            {
                var boxLocal = _strongBoxLocalMap![capture];
                _ir.Emit( IROp.LoadLocal, boxLocal );
            }

            // Invoke the binder to produce the correctly-typed delegate
            var binderInvoke = binder.GetType().GetMethod( "Invoke" )!;
            _ir.Emit( IROp.CallVirt, _ir.AddOperand( binderInvoke ) );
        }
    }

    // The lambda becomes a static method whose first argument holds its captured variables.
    // A delegate bound to that argument has the lambda's own signature.

    private void LowerNestedMethod( LambdaExpression lambda )
    {
        var captures = FindCaptures( lambda );

        var environment = Expression.Parameter( typeof( object[] ), "$environment" );
        var parameters = new ParameterExpression[lambda.Parameters.Count + 1];

        parameters[0] = environment;

        for ( var i = 0; i < lambda.Parameters.Count; i++ )
            parameters[i + 1] = lambda.Parameters[i];

        var body = lambda.Body;

        if ( captures.Count > 0 )
        {
            // Unpack each box once, then read the variables through the boxes

            var boxes = new ParameterExpression[captures.Count];
            var replacements = new Dictionary<ParameterExpression, Expression>( captures.Count );
            var expressions = new Expression[captures.Count + 1];

            for ( var i = 0; i < captures.Count; i++ )
            {
                boxes[i] = Expression.Variable( StrongBoxType( captures[i].Type ), $"$box_{captures[i].Name}" );

                var value = Expression.Field( boxes[i], "Value" );
                replacements[captures[i]] = value.Type == captures[i].Type ? value : Expression.Convert( value, captures[i].Type );
                expressions[i] = Expression.Assign( boxes[i],
                    Expression.Convert( Expression.ArrayIndex( environment, Expression.Constant( i ) ), boxes[i].Type ) );
            }

            expressions[^1] = new CaptureRewriter( replacements ).Visit( body )!;
            body = Expression.Block( lambda.ReturnType, boxes, expressions );
        }

        var method = _nestedMethods!( parameters, body, lambda.ReturnType );

        _ir.EmitLoadConst( captures.Count );
        _ir.Emit( IROp.NewArray, _ir.AddOperand( typeof( object ) ) );

        for ( var i = 0; i < captures.Count; i++ )
        {
            _ir.Emit( IROp.Dup );
            _ir.EmitLoadConst( i );
            _ir.Emit( IROp.LoadLocal, _strongBoxLocalMap![captures[i]] );
            _ir.Emit( IROp.StoreElement, _ir.AddOperand( typeof( object ) ) );
        }

        _ir.Emit( IROp.LoadFunction, _ir.AddOperand( method ) );
        _ir.Emit( IROp.NewObj, _ir.AddOperand( lambda.Type.GetConstructors()[0] ) );
    }

    // The referenced set is collected in one traversal, so that adding a capture does not add a pass.

    private List<ParameterExpression> FindCaptures( LambdaExpression lambda )
    {
        var captures = new List<ParameterExpression>();

        if ( _capturedVariables == null || _strongBoxLocalMap == null )
            return captures;

        var referenced = ReferencedVariables( lambda.Body );

        foreach ( var variable in _capturedVariables )
        {
            // A parameter of the lambda hides a variable that is the same object

            if ( _strongBoxLocalMap.ContainsKey( variable ) && referenced.Contains( variable ) && !lambda.Parameters.Contains( variable ) )
                captures.Add( variable );
        }

        return captures;
    }

    /// <summary>
    /// Build a binder delegate that takes StrongBox locals and returns a delegate
    /// with the original lambda's signature. The binder partially applies the
    /// captured variables to the inner compiled delegate.
    /// </summary>
    private static Delegate BuildClosureBinder(
        LambdaExpression nestedLambda,
        ClosureInfo closureInfo )
    {
        // Create parameter expressions for StrongBox parameters (binder's args)
        var boxParams = new ParameterExpression[closureInfo.Captures.Count];
        for ( var i = 0; i < closureInfo.Captures.Count; i++ )
        {
            var captureType = closureInfo.Captures[i].Type;
            var strongBoxType = typeof( StrongBox<> ).MakeGenericType( captureType );
            boxParams[i] = Expression.Parameter( strongBoxType, ClosurePrefix + closureInfo.Captures[i].Name );
        }

        // Create parameter expressions for the original lambda's parameters
        var originalParams = new ParameterExpression[nestedLambda.Parameters.Count];
        for ( var i = 0; i < nestedLambda.Parameters.Count; i++ )
        {
            originalParams[i] = Expression.Parameter(
                nestedLambda.Parameters[i].Type, nestedLambda.Parameters[i].Name );
        }

        // Build the inner call: closureInfo.CompiledDelegate(originalParams..., boxParams...)
        var invokeArgs = new Expression[originalParams.Length + boxParams.Length];
        for ( var i = 0; i < originalParams.Length; i++ )
            invokeArgs[i] = originalParams[i];
        for ( var i = 0; i < boxParams.Length; i++ )
            invokeArgs[originalParams.Length + i] = boxParams[i];

        var innerCall = Expression.Invoke(
            Expression.Constant( closureInfo.CompiledDelegate ),
            invokeArgs );

        // Build the inner wrapper lambda with the original signature:
        //   (originalParams...) => compiledDelegate(originalParams..., boxParams...)
        var innerWrapper = Expression.Lambda( nestedLambda.Type, innerCall, originalParams );

        // Build the outer binder lambda that takes StrongBox params and returns
        // the correctly-typed delegate:
        //   (boxParams...) => innerWrapper
        //
        // Determine the binder delegate type: Func<StrongBox<T1>, ..., OriginalDelegateType>
        var binderParamTypes = new Type[boxParams.Length + 1];
        for ( var i = 0; i < boxParams.Length; i++ )
            binderParamTypes[i] = boxParams[i].Type;
        binderParamTypes[^1] = nestedLambda.Type; // return type = original delegate type

        var binderDelegateType = Expression.GetFuncType( binderParamTypes );
        var binderLambda = Expression.Lambda( binderDelegateType, innerWrapper, boxParams );

        // Compile the binder using System compiler (one-time cost at lowering time)
        return binderLambda.Compile();
    }

    /// <summary>
    /// Lower an invocation expression (Expression.Invoke).
    /// For closure lambdas, passes the StrongBox locals as extra arguments.
    /// For non-closure delegates, calls Invoke normally.
    /// </summary>
    private void LowerInvoke( InvocationExpression node )
    {
        // A lambda invoked in place is inlined: no delegate, no closure, no allocation.
        if ( InvocationInliner.CanInline( node, out var inlinable ) )
        {
            LowerExpression( InvocationInliner.Inline( inlinable!, node.Arguments ) );
            return;
        }

        // Check if this invocation targets a nested lambda that may have closures
        if ( _nestedMethods == null && node.Expression is LambdaExpression lambdaExpr )
        {
            var closureInfo = GetOrBuildClosureInfo( lambdaExpr );

            if ( closureInfo != null )
            {
                // Closure lambda: load compiled delegate, args, and StrongBox locals
                _ir.EmitLoadConst( closureInfo.CompiledDelegate );

                var invokeMethod = closureInfo.CompiledDelegate.GetType().GetMethod( "Invoke" )!;

                // Lower the original arguments
                var closureWriteBacks = LowerArguments( invokeMethod.GetParameters(), node.Arguments );

                // Load the StrongBox locals for captured variables
                foreach ( var capture in closureInfo.Captures )
                {
                    var boxLocal = _strongBoxLocalMap![capture];
                    _ir.Emit( IROp.LoadLocal, boxLocal );
                }

                // Call Invoke on the rewritten delegate type (original params + StrongBox params)
                _ir.Emit( IROp.CallVirt, _ir.AddOperand( invokeMethod ) );
                WriteBack( closureWriteBacks );
                return;
            }

            // No captures -- compile the lambda directly and invoke
            var compiledDelegate = _nestedCompiler != null ? _nestedCompiler( lambdaExpr ) : lambdaExpr.Compile();
            _ir.EmitLoadConst( compiledDelegate );

            var delegateInvokeMethod = compiledDelegate.GetType().GetMethod( "Invoke" )!;
            var delegateWriteBacks = LowerArguments( delegateInvokeMethod.GetParameters(), node.Arguments );

            _ir.Emit( IROp.CallVirt, _ir.AddOperand( delegateInvokeMethod ) );
            WriteBack( delegateWriteBacks );
            return;
        }

        // An expression is compiled before it can be invoked

        var target = typeof( LambdaExpression ).IsAssignableFrom( node.Expression.Type )
            ? Expression.Call( node.Expression, node.Expression.Type.GetMethod( nameof( LambdaExpression.Compile ), Type.EmptyTypes )! )
            : node.Expression;

        // Generic delegate invocation -- lower the target and arguments
        LowerExpression( target );

        var invokeMethod2 = target.Type.GetMethod( "Invoke", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance )!;
        var writeBacks = LowerArguments( invokeMethod2.GetParameters(), node.Arguments );

        _ir.Emit( IROp.CallVirt, _ir.AddOperand( invokeMethod2 ) );
        WriteBack( writeBacks );
    }

    /// <summary>
    /// Get or build the closure info for a nested lambda. Returns null if the
    /// lambda has no captured variables and doesn't need closure treatment.
    /// </summary>
    private ClosureInfo? GetOrBuildClosureInfo( LambdaExpression lambda )
    {
        // Check if already built
        if ( _closureInfoMap?.TryGetValue( lambda, out var existing ) == true )
        {
            return existing;
        }

        // Find which captured variables this nested lambda references.
        var innerCaptures = FindCaptures( lambda );

        if ( innerCaptures.Count == 0 )
        {
            return null;
        }

        // Build the closure: rewrite inner lambda to take StrongBox<T> parameters
        var boxParams = new ParameterExpression[innerCaptures.Count];
        var boxTypes = new Type[innerCaptures.Count];

        for ( var i = 0; i < innerCaptures.Count; i++ )
        {
            var strongBoxType = typeof( StrongBox<> ).MakeGenericType( innerCaptures[i].Type );
            boxParams[i] = Expression.Parameter( strongBoxType, ClosurePrefix + innerCaptures[i].Name );
            boxTypes[i] = strongBoxType;
        }

        // Build a mapping from captured variable to StrongBox<T>.Value access
        var replacements = new Dictionary<ParameterExpression, Expression>( innerCaptures.Count );
        for ( var i = 0; i < innerCaptures.Count; i++ )
        {
            var valueField = boxTypes[i].GetField( "Value" )!;
            replacements[innerCaptures[i]] = Expression.Field( boxParams[i], valueField );
        }

        // Rewrite the inner lambda body to use StrongBox parameters
        var rewrittenBody = (Expression) new CaptureRewriter( replacements ).Visit( lambda.Body )!;

        // Build a new lambda that takes the original params + StrongBox params
        var allParams = new List<ParameterExpression>( lambda.Parameters.Count + innerCaptures.Count );
        allParams.AddRange( lambda.Parameters );
        allParams.AddRange( boxParams );

        // If the original lambda has a void return type but the rewritten body has
        // a non-void type, wrap in a void block to discard the value.
        var originalReturnType = lambda.ReturnType;
        if ( originalReturnType == typeof( void ) && rewrittenBody.Type != typeof( void ) )
        {
            rewrittenBody = Expression.Block( typeof( void ), rewrittenBody );
        }

        // Build the correct delegate type that matches the original return type
        // but includes the extra StrongBox parameters.
        var allParamTypes = new Type[allParams.Count];
        for ( var i = 0; i < allParams.Count; i++ )
            allParamTypes[i] = allParams[i].Type;
        Type delegateType;

        if ( originalReturnType == typeof( void ) )
        {
            delegateType = Expression.GetActionType( allParamTypes );
        }
        else
        {
            var funcTypes = new Type[allParamTypes.Length + 1];
            Array.Copy( allParamTypes, funcTypes, allParamTypes.Length );
            funcTypes[^1] = originalReturnType;
            delegateType = Expression.GetFuncType( funcTypes );
        }

        // Create and compile the rewritten lambda with explicit delegate type
        var rewrittenLambda = Expression.Lambda( delegateType, rewrittenBody, allParams );
        var compiledInner = _nestedCompiler != null ? _nestedCompiler( rewrittenLambda ) : rewrittenLambda.Compile();

        var closureInfo = new ClosureInfo( compiledInner, innerCaptures );
        _closureInfoMap ??= new( 2 );
        _closureInfoMap[lambda] = closureInfo;
        return closureInfo;
    }

    /// <summary>
    /// Check if an expression tree references a specific parameter variable.
    /// </summary>
    /// <summary>
    /// Collect every <see cref="ParameterExpression"/> referenced anywhere in an
    /// expression. Visitor-based so that no node type is silently skipped: a walk that
    /// misses one under-reports references, and the capture is then compiled as an
    /// unshared local.
    /// </summary>
    private static HashSet<ParameterExpression> ReferencedVariables( Expression? node )
    {
        var scanner = new ReferenceCollector();

        if ( node != null )
            scanner.Visit( node );

        return scanner.Referenced;
    }

    private sealed class ReferenceCollector : DeepVisitor
    {
        public HashSet<ParameterExpression> Referenced { get; } = [];

        protected override Expression VisitParameter( ParameterExpression node )
        {
            Referenced.Add( node );
            return node;
        }
    }

    // --- Helpers ---

    /// <summary>
    /// Returns the zero constant for a numeric type, used for checked negation (0 - value).
    /// </summary>
    private static object GetZeroForType( Type type )
    {
        if ( type == typeof( int ) ) return 0;
        if ( type == typeof( long ) ) return 0L;
        if ( type == typeof( short ) ) return (short) 0;
        if ( type == typeof( sbyte ) ) return (sbyte) 0;
        if ( type == typeof( float ) ) return 0f;
        if ( type == typeof( double ) ) return 0d;
        if ( type == typeof( decimal ) ) return 0m;
        throw new NotSupportedException( $"NegateChecked is not supported for type {type.Name}." );
    }

    private static object GetOneForType( Type type )
    {
        if ( type == typeof( int ) ) return 1;
        if ( type == typeof( long ) ) return 1L;
        if ( type == typeof( uint ) ) return 1U;
        if ( type == typeof( ulong ) ) return 1UL;
        if ( type == typeof( short ) ) return (short) 1;
        if ( type == typeof( ushort ) ) return (ushort) 1;
        if ( type == typeof( sbyte ) ) return (sbyte) 1;
        if ( type == typeof( byte ) ) return (byte) 1;
        if ( type == typeof( float ) ) return 1f;
        if ( type == typeof( double ) ) return 1d;
        if ( type == typeof( decimal ) ) return 1m;
        throw new NotSupportedException( $"Increment/Decrement is not supported for type {type.Name}." );
    }

    private static bool IsFloatingPoint( Type type )
    {
        return type == typeof( float ) || type == typeof( double );
    }

    private static bool IsUnsigned( Type type )
    {
        return type == typeof( uint ) || type == typeof( ulong )
            || type == typeof( byte ) || type == typeof( ushort );
    }

    private static bool IsUnsignedOrFloat( Type type )
    {
        return IsUnsigned( type ) || IsFloatingPoint( type );
    }

    // --- Closure infrastructure ---

    // The name of a parameter that holds the box of a captured variable. One that is captured again
    // gets the prefix again.

    private const string ClosurePrefix = "$closure ";

    internal static int ClosureDepth( string name )
    {
        var depth = 0;

        while ( string.CompareOrdinal( name, depth * ClosurePrefix.Length, ClosurePrefix, 0, ClosurePrefix.Length ) == 0 )
            depth++;

        return depth;
    }

    /// <summary>
    /// Contains info about a compiled closure: the inner delegate and which
    /// captured variables it needs as StrongBox arguments.
    /// </summary>
    private record ClosureInfo( Delegate CompiledDelegate, List<ParameterExpression> Captures );

    /// <summary>
    /// An ExpressionVisitor that replaces captured ParameterExpression references
    /// with StrongBox&lt;T&gt;.Value field accesses. A declaration of the same variable
    /// object inside the lambda hides the captured one, so its references are left alone.
    /// </summary>
    internal class CaptureRewriter : DeepVisitor
    {
        private readonly Dictionary<ParameterExpression, Expression> _replacements;
        private readonly List<ParameterExpression> _shadowed = [];

        public CaptureRewriter( Dictionary<ParameterExpression, Expression> replacements )
        {
            _replacements = replacements;
        }

        protected override Expression VisitParameter( ParameterExpression node )
        {
            return TryGetReplacement( node, out var replacement )
                ? replacement!
                : base.VisitParameter( node );
        }

        protected override Expression VisitBlock( BlockExpression node )
        {
            var mark = Shadow( node.Variables );
            var result = base.VisitBlock( node );
            Unshadow( mark );

            return result;
        }

        protected override CatchBlock VisitCatchBlock( CatchBlock node )
        {
            if ( node.Variable == null )
                return base.VisitCatchBlock( node );

            var mark = Shadow( [node.Variable] );
            var result = base.VisitCatchBlock( node );
            Unshadow( mark );

            return result;
        }

        protected override Expression VisitLambda<T>( Expression<T> node )
        {
            var mark = Shadow( node.Parameters );
            var result = base.VisitLambda( node );
            Unshadow( mark );

            return result;
        }

        protected override Expression VisitExtension( Expression node )
        {
            if ( node is not ICoroutineBoundary boundary )
                return base.VisitExtension( node );

            var mark = Shadow( boundary.Variables );
            var result = base.VisitExtension( node );
            Unshadow( mark );

            return result;
        }

        protected override Expression VisitRuntimeVariables( RuntimeVariablesExpression node )
        {
            // The node takes only variables, and a captured one is now a field of its box

            var boxes = new Expression[node.Variables.Count];
            var own = new List<ParameterExpression>();

            for ( var index = 0; index < boxes.Length; index++ )
            {
                var variable = node.Variables[index];

                if ( TryGetReplacement( variable, out var replacement ) )
                {
                    // The field is wrapped in a conversion when its type is still being built
                    var field = (MemberExpression) ( replacement is UnaryExpression convert ? convert.Operand : replacement! );
                    boxes[index] = Expression.Convert( field.Expression!, typeof( IStrongBox ) );
                }
                else
                {
                    boxes[index] = Expression.Constant( null, typeof( IStrongBox ) );
                    own.Add( variable );
                }
            }

            return own.Count == boxes.Length
                ? node
                : Expression.Call(
                    typeof( RuntimeVariablesHelper ).GetMethod( nameof( RuntimeVariablesHelper.Merge ) )!,
                    Expression.NewArrayInit( typeof( IStrongBox ), boxes ),
                    Expression.RuntimeVariables( own ) );
        }

        private bool TryGetReplacement( ParameterExpression node, out Expression? replacement ) =>
            _replacements.TryGetValue( node, out replacement ) && !_shadowed.Contains( node );

        private int Shadow( IReadOnlyList<ParameterExpression> variables )
        {
            var mark = _shadowed.Count;

            for ( var index = 0; index < variables.Count; index++ )
            {
                if ( _replacements.ContainsKey( variables[index] ) )
                    _shadowed.Add( variables[index] );
            }

            return mark;
        }

        private void Unshadow( int mark ) => _shadowed.RemoveRange( mark, _shadowed.Count - mark );

        protected override Expression VisitBinary( BinaryExpression node )
        {
            if ( node.NodeType == ExpressionType.Assign && node.Left is ParameterExpression param
                && TryGetReplacement( param, out var replacement ) )
            {
                // Rewrite: Assign(param, value) -> Assign(box.Value, value)
                var newRight = Visit( node.Right );
                return Expression.Assign( replacement!, newRight! );
            }

            return base.VisitBinary( node );
        }
    }
}
