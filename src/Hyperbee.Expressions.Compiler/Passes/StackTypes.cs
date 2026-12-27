using System.Reflection;
using Hyperbee.Expressions.Compiler.IR;

namespace Hyperbee.Expressions.Compiler.Passes;

/// <summary>
/// Follows the types on the evaluation stack through an IR instruction stream, so that
/// <see cref="StackSpillPass"/> can declare a temporary for each.
/// </summary>
/// <remarks>
/// The types are those the CLR tracks. An integer narrower than 32 bits, a bool, a char and
/// an enum are all held as the integer they widen to, so a temporary never truncates one.
/// </remarks>
internal sealed class StackTypes( IRBuilder ir )
{
    private readonly Dictionary<int, Type[]> _labels = new();
    private List<Type> _types = new( 8 );

    /// <summary>The number of values on the stack. Zero where the code cannot be reached.</summary>
    public int Count => _types.Count;

    /// <summary>False between an unconditional jump and the next label.</summary>
    public bool IsReachable { get; private set; } = true;

    /// <summary>Remove the top value and return its type.</summary>
    public Type Pop()
    {
        // Code after a jump or a throw goes on as if the value it never produced were there

        if ( _types.Count == 0 )
            return typeof( object );

        var type = _types[^1];
        _types.RemoveAt( _types.Count - 1 );
        return type;
    }

    /// <summary>Apply the effect of an instruction.</summary>
    public void Apply( IRInstruction instruction )
    {
        // Nothing before the next label or exception boundary runs, so its effect is moot

        if ( !IsReachable && !IsBoundary( instruction.Op ) )
            return;

        switch ( instruction.Op )
        {
            case IROp.Nop:
            case IROp.Constrained:
            case IROp.InitObj:
            case IROp.Negate:
            case IROp.NegateChecked:
            case IROp.Not:
                break;

            case IROp.LoadConst:
                Push( ir.GetOperandType( instruction.Operand ) ?? ir.Operands[instruction.Operand]?.GetType() ?? typeof( object ) );
                break;

            case IROp.LoadFunction:
                Push( typeof( IntPtr ) );
                break;

            case IROp.LoadInt:
                Push( typeof( int ) );
                break;

            case IROp.LoadNull:
                Push( typeof( object ) );
                break;

            case IROp.LoadLocal:
                Push( ir.Locals[instruction.Operand].Type );
                break;

            case IROp.LoadAddress:
                Push( ir.Locals[instruction.Operand].Type.MakeByRefType() );
                break;

            case IROp.LoadArg:
                Push( ir.GetArgumentType( instruction.Operand ) );
                break;

            case IROp.LoadArgAddress:
                Push( ir.GetArgumentType( instruction.Operand ).MakeByRefType() );
                break;

            case IROp.LoadStaticField:
                Push( Operand<FieldInfo>( instruction ).FieldType );
                break;

            case IROp.LoadStaticFieldAddress:
                Push( Operand<FieldInfo>( instruction ).FieldType.MakeByRefType() );
                break;

            case IROp.LoadObject:
                Replace( 1, Operand<Type>( instruction ) );
                break;

            case IROp.LoadToken:
                Push( typeof( RuntimeTypeHandle ) );
                break;

            case IROp.Dup:
                var top = Pop();
                _types.Add( top );
                _types.Add( top );
                break;

            case IROp.Pop:
            case IROp.StoreLocal:
            case IROp.StoreArg:
            case IROp.StoreStaticField:
                Pop();
                break;

            case IROp.LoadField:
                Replace( 1, Operand<FieldInfo>( instruction ).FieldType );
                break;

            case IROp.LoadFieldAddress:
                Replace( 1, Operand<FieldInfo>( instruction ).FieldType.MakeByRefType() );
                break;

            case IROp.StoreField:
            case IROp.StoreObject:
                Drop( 2 );
                break;

            case IROp.LoadElement:
                Replace( 2, Operand<Type>( instruction ) );
                break;

            case IROp.LoadElementAddress:
                Replace( 2, Operand<Type>( instruction ).MakeByRefType() );
                break;

            case IROp.StoreElement:
                Drop( 3 );
                break;

            case IROp.LoadArrayLength:
                Replace( 1, typeof( int ) );
                break;

            case IROp.NewArray:
                Replace( 1, Operand<Type>( instruction ).MakeArrayType() );
                break;

            // The result has the type of the left operand, which is the one left behind

            case IROp.Add:
            case IROp.Sub:
            case IROp.Mul:
            case IROp.Div:
            case IROp.DivUn:
            case IROp.Rem:
            case IROp.RemUn:
            case IROp.AddChecked:
            case IROp.SubChecked:
            case IROp.MulChecked:
            case IROp.AddCheckedUn:
            case IROp.SubCheckedUn:
            case IROp.MulCheckedUn:
            case IROp.And:
            case IROp.Or:
            case IROp.Xor:
            case IROp.LeftShift:
            case IROp.RightShift:
            case IROp.RightShiftUn:
                Pop();
                break;

            case IROp.Ceq:
            case IROp.Clt:
            case IROp.Cgt:
            case IROp.CltUn:
            case IROp.CgtUn:
                Replace( 2, typeof( int ) );
                break;

            case IROp.Convert:
            case IROp.ConvertUn:
            case IROp.ConvertChecked:
            case IROp.ConvertCheckedUn:
            case IROp.UnboxAny:
            case IROp.CastClass:
                Replace( 1, Operand<Type>( instruction ) );
                break;

            case IROp.Box:
                Replace( 1, typeof( object ) );
                break;

            case IROp.IsInst:
                var test = Operand<Type>( instruction );
                Replace( 1, test.IsValueType ? typeof( object ) : test );
                break;

            case IROp.Unbox:
                Replace( 1, Operand<Type>( instruction ).MakeByRefType() );
                break;

            case IROp.Call:
            case IROp.CallVirt:
                var method = Operand<MethodInfo>( instruction );
                Drop( method.GetParameters().Length + ( method.IsStatic ? 0 : 1 ) );

                if ( method.ReturnType != typeof( void ) )
                    Push( method.ReturnType );
                break;

            case IROp.NewObj:
                var constructor = Operand<ConstructorInfo>( instruction );
                Replace( constructor.GetParameters().Length, constructor.DeclaringType! );
                break;

            case IROp.Branch:
                Record( instruction.Operand );
                Stop();
                break;

            case IROp.BranchTrue:
            case IROp.BranchFalse:
                Drop( 1 );
                Record( instruction.Operand );
                break;

            case IROp.Switch:
                Drop( 1 );
                foreach ( var label in Operand<int[]>( instruction ) )
                    Record( label );
                break;

            case IROp.Label:
                // A label that only a later jump reaches is in statement position, where the
                // stack is empty

                if ( _labels.TryGetValue( instruction.Operand, out var recorded ) )
                    _types = IsReachable ? Merge( recorded, _types ) : [.. recorded];

                IsReachable = true;
                break;

            case IROp.BeginCatch:
                Begin( Operand<Type>( instruction ) );
                break;

            case IROp.BeginFilter:
            case IROp.BeginFilteredCatch:
                Begin( typeof( object ) );
                break;

            case IROp.BeginTry:
            case IROp.BeginFinally:
            case IROp.BeginFault:
            case IROp.EndTryCatch:
                Begin();
                break;

            case IROp.Leave:
            case IROp.Ret:
            case IROp.Throw:
            case IROp.Rethrow:
                Stop();
                break;

            default:
                throw new NotSupportedException( $"The stack effect of IR op {instruction.Op} is not known." );
        }
    }

    /// <summary>The type to declare for a temporary that holds a value of the given stack type.</summary>
    /// <remarks>
    /// The emitting context may not be able to see a private type, and a reference is as good
    /// through its nearest visible base.
    /// </remarks>
    public static Type LocalType( Type type )
    {
        while ( !type.IsValueType && !type.IsByRef && !type.IsVisible )
            type = type.BaseType ?? typeof( object );

        return type;
    }

    private static bool IsBoundary( IROp op )
        => op is IROp.Label
            or IROp.BeginTry
            or IROp.BeginCatch
            or IROp.BeginFilter
            or IROp.BeginFilteredCatch
            or IROp.BeginFinally
            or IROp.BeginFault
            or IROp.EndTryCatch;

    private T Operand<T>( IRInstruction instruction ) => (T) ir.Operands[instruction.Operand];

    private void Push( Type type ) => _types.Add( Widen( type ) );

    private void Drop( int count )
    {
        for ( var i = 0; i < count; i++ )
            Pop();
    }

    private void Replace( int count, Type type )
    {
        Drop( count );
        Push( type );
    }

    private void Record( int label )
        => _labels[label] = _labels.TryGetValue( label, out var recorded )
            ? [.. Merge( recorded, _types )]
            : [.. _types];

    /// <summary>Note that what follows can't be reached from here.</summary>
    public void Stop()
    {
        _types.Clear();
        IsReachable = false;
    }

    private void Begin( Type? exception = null )
    {
        _types.Clear();
        IsReachable = true;

        if ( exception != null )
            _types.Add( exception );
    }

    // The arms of a conditional can leave different reference types, such as a string and an
    // object. Both are safe to hold as the wider one.

    private static List<Type> Merge( IReadOnlyList<Type> left, IReadOnlyList<Type> right )
    {
        var count = Math.Min( left.Count, right.Count );
        var merged = new List<Type>( count );

        for ( var i = 0; i < count; i++ )
            merged.Add( Wider( left[i], right[i] ) );

        return merged;
    }

    private static Type Wider( Type left, Type right )
    {
        if ( left == right || left.IsValueType || left.IsByRef )
            return left;

        if ( left.IsAssignableFrom( right ) )
            return left;

        return right.IsAssignableFrom( left ) ? right : typeof( object );
    }

    private static Type Widen( Type type )
    {
        if ( type.IsEnum )
            type = Enum.GetUnderlyingType( type );

        return Type.GetTypeCode( type ) switch
        {
            TypeCode.Boolean or TypeCode.Char or TypeCode.SByte or TypeCode.Byte
                or TypeCode.Int16 or TypeCode.UInt16 or TypeCode.UInt32 => typeof( int ),
            TypeCode.UInt64 => typeof( long ),
            _ => type
        };
    }
}
