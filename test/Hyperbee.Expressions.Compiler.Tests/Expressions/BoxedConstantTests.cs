using System.Linq.Expressions;
using static System.Linq.Expressions.Expression;

namespace Hyperbee.Expressions.Compiler.Tests.Expressions;

// A constant can be declared as a wider reference type than its value, such as a boxed int
// declared as object. What reaches the stack then has to be the box, not the bare value.

[TestClass]
public class BoxedConstantTests
{
    public static IEnumerable<object[]> Values() =>
    [
        [6], [0], [-1], [70000], [6L], [6u], [6ul], [(byte) 6], [(sbyte) -6], [(short) 6], [(ushort) 6], [1.5], [1.5f], [true], [false], ['c'],
        [(nint) 6], [DayOfWeek.Friday], [5.0m], [Guid.Empty], [new DateTime( 2026, 12, 22 )], ["text"]
    ];

    [TestMethod]
    [DynamicData( nameof( Values ) )]
    public void Constant_DeclaredAsObject_ShouldBeBoxed( object value )
    {
        var boxed = Constant( value, typeof( object ) );

        Assert.AreEqual( value, HyperbeeCompiler.Compile( Lambda<Func<object>>( boxed ) )() );
        Assert.AreEqual( value.GetType() + ":" + value, HyperbeeCompiler.Compile( Lambda<Func<string>>( Call( Describe( typeof( object ) ), boxed ) ) )() );

        var unboxed = value is string ? Convert( boxed, typeof( string ) ) : Unbox( boxed, value.GetType() );
        Assert.AreEqual( value, HyperbeeCompiler.Compile( Lambda<Func<object>>( Convert( unboxed, typeof( object ) ) ) )() );
    }

    [TestMethod]
    [DynamicData( nameof( Values ) )]
    public void Constant_DeclaredAsAnInterface_ShouldBeBoxed( object value )
    {
        var boxed = Constant( value, typeof( IComparable ) );

        Assert.AreEqual( value.GetType() + ":" + value, HyperbeeCompiler.Compile( Lambda<Func<string>>( Call( Describe( typeof( IComparable ) ), boxed ) ) )() );
        Assert.AreEqual( 0, HyperbeeCompiler.Compile( Lambda<Func<int>>( Call( boxed, nameof( IComparable.CompareTo ), null, boxed ) ) )() );
    }

    [TestMethod]
    public void Constant_DeclaredAsValueType_ShouldBeBoxed()
        => Assert.AreEqual( 6, HyperbeeCompiler.Compile( Lambda<Func<ValueType>>( Constant( 6, typeof( ValueType ) ) ) )() );

    [TestMethod]
    public void ObjectArray_OfConstants_ShouldHoldBoxes()
    {
        var array = NewArrayInit( typeof( object ), Constant( 6, typeof( object ) ), Constant( true, typeof( object ) ), Constant( "text" ) );
        CollectionAssert.AreEqual( new object[] { 6, true, "text" }, HyperbeeCompiler.Compile( Lambda<Func<object[]>>( array ) )() );
    }

    private static System.Reflection.MethodInfo Describe( Type type )
        => typeof( BoxedConstantTests ).GetMethod( nameof( DescribeValue ) )!.MakeGenericMethod( type );

    public static string DescribeValue<T>( T value ) => value!.GetType() + ":" + value;
}
