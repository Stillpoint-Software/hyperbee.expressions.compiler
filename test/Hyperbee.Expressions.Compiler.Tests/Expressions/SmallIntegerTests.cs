using System.Linq.Expressions;
using Hyperbee.Expressions.Compiler.Tests.TestSupport;
using static System.Linq.Expressions.Expression;

namespace Hyperbee.Expressions.Compiler.Tests.Expressions;

/// <summary>
/// The stack calculates in 32 bits, so a result of a smaller type has to be cut to its size before
/// anything else uses it. Returning it, or storing it, hides a result that was not.
/// </summary>
[TestClass]
public class SmallIntegerTests
{
    private static readonly object[][] Values =
    [
        [(byte) 0, (byte) 1, (byte) 200, byte.MaxValue],
        [sbyte.MinValue, (sbyte) -1, (sbyte) 3, sbyte.MaxValue],
        [short.MinValue, (short) -1, (short) 3, short.MaxValue],
        [(ushort) 0, (ushort) 1, (ushort) 40000, ushort.MaxValue]
    ];

    private static readonly ExpressionType[] Binary =
    [
        ExpressionType.Add, ExpressionType.Subtract, ExpressionType.Multiply, ExpressionType.Divide, ExpressionType.Modulo,
        ExpressionType.And, ExpressionType.Or, ExpressionType.ExclusiveOr, ExpressionType.LeftShift, ExpressionType.RightShift
    ];

    private static readonly ExpressionType[] Unary =
    [
        ExpressionType.Negate, ExpressionType.UnaryPlus, ExpressionType.Not, ExpressionType.OnesComplement, ExpressionType.Increment, ExpressionType.Decrement,
        ExpressionType.PreIncrementAssign, ExpressionType.PostIncrementAssign, ExpressionType.PreDecrementAssign, ExpressionType.PostDecrementAssign
    ];

    [TestMethod]
    [DataRow( CompilerType.System, false )]
    [DataRow( CompilerType.System, true )]
    [DataRow( CompilerType.Hyperbee, false )]
    [DataRow( CompilerType.Hyperbee, true )]
    public void Result_ShouldBeCutToItsSize_WhenItIsUsedAtOnce( CompilerType compilerType, bool isNullable )
    {
        var failures = new List<string>();
        var count = 0;

        foreach ( var values in Values )
        {
            var plain = values[0].GetType();
            var type = isNullable ? typeof( Nullable<> ).MakeGenericType( plain ) : plain;

            foreach ( var a in values )
            {
                foreach ( var op in Unary )
                    Check( op, type, a, null );

                foreach ( var op in Binary )
                {
                    var isShift = op is ExpressionType.LeftShift or ExpressionType.RightShift;
                    object[] others = isShift ? [0, 1, 9, 17] : values;

                    foreach ( var b in others )
                        Check( op, type, a, b );
                }
            }
        }

        Assert.IsTrue( count > 200, $"only {count} operators were compared" );
        Assert.AreEqual( 0, failures.Count, string.Join( "\n", failures.Take( 20 ) ) );
        return;

        void Check( ExpressionType op, Type type, object a, object b )
        {
            LambdaExpression lambda;

            try
            {
                var x = Variable( type, "x" );
                var right = b == null ? null : Constant( b, isNullable ? typeof( Nullable<> ).MakeGenericType( b.GetType() ) : b.GetType() );
                var value = b == null ? MakeUnary( op, x, null ) : (Expression) MakeBinary( op, x, right! );

                // The conversion and the comparison both take the value from the stack

                var y = Variable( type, "y" );
                var wide = isNullable ? typeof( int? ) : typeof( int );

                lambda = Lambda<Func<string>>( Block(
                    [x, y],
                    Assign( x, Constant( a, type ) ),
                    Assign( y, value ),
                    Assign( x, Constant( a, type ) ),
                    Call( typeof( string ), nameof( string.Concat ), null,
                        Convert( Convert( value, wide ), typeof( object ) ),
                        Constant( " ", typeof( object ) ),
                        Convert( Block( Assign( x, Constant( a, type ) ), Equal( value, y ) ), typeof( object ) ) ) ) );
            }
            catch ( InvalidOperationException )
            {
                return; // the type has no such operator
            }

            // .NET's compiler does not cut this one, and gives 32768. Its interpreter does, as C# does.

            if ( compilerType == CompilerType.System && op == ExpressionType.Negate && a is short.MinValue )
                return;

            count++;

            var typed = (Expression<Func<string>>) lambda;
            var expected = Try( typed, CompilerType.Interpret );
            var actual = Try( typed, compilerType );

            if ( expected != actual )
                failures.Add( $"{type} {a} {op} {b}: expected {expected}, got {actual}" );
        }
    }

    private static string Try( Expression<Func<string>> lambda, CompilerType compilerType )
    {
        try
        {
            return lambda.Compile( compilerType )();
        }
        catch ( Exception ex )
        {
            return ex.GetType().Name;
        }
    }
}
